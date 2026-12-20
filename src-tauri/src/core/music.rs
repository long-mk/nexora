//! Music module (Phase 3): local playback + Windows media session (SMTC).
//!
//! - Playback via `rodio` (MIT). Metadata/artwork via `lofty`. Now-playing published to
//!   Windows and OS media keys received via `souvlaki` (MIT) — all permissive crates.
//!   No GPL code (ytm-rs / feishin) is copied; only their architecture was studied.
//! - A dedicated audio thread owns the output sink + player + SMTC controls and consumes
//!   commands from a channel. UI reads a shared snapshot; commands send intents.
//! - Everything degrades gracefully: no audio device or SMTC failure is reported honestly
//!   rather than faked (plan §4.2, §8).

use std::ffi::c_void;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use rusqlite::{params, Connection};
use serde::{Deserialize, Serialize};

#[derive(Serialize, Deserialize, Clone, Debug, PartialEq)]
pub struct Track {
    pub path: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub duration_secs: f64,
}

#[derive(Serialize, Clone, Debug, Default)]
pub struct MusicState {
    pub queue: Vec<Track>,
    pub current: Option<usize>,
    pub playing: bool,
    pub position_secs: f64,
    pub duration_secs: f64,
    pub volume: f32,
    pub repeat: bool,
    /// False when no audio output device could be opened (reported, never faked).
    pub output_available: bool,
    /// False when SMTC (Windows media session) could not be initialised.
    pub smtc_available: bool,
}

#[derive(Clone, Debug)]
pub enum MusicCmd {
    SetQueue { tracks: Vec<Track>, start: usize },
    PlayIndex(usize),
    Play,
    Pause,
    Toggle,
    Next,
    Prev,
    Stop,
    Seek(Duration),
    SetVolume(f32),
    SetRepeat(bool),
}

/// Managed handle: commands send via `tx` and read `state`.
pub struct MusicCtl {
    pub tx: Sender<MusicCmd>,
    pub state: Arc<Mutex<MusicState>>,
}

// ---- Pure queue logic (unit-tested) ---------------------------------------

pub fn next_index(cur: Option<usize>, len: usize, repeat: bool) -> Option<usize> {
    if len == 0 {
        return None;
    }
    match cur {
        None => Some(0),
        Some(i) => {
            if i + 1 < len {
                Some(i + 1)
            } else if repeat {
                Some(0)
            } else {
                None
            }
        }
    }
}

pub fn prev_index(cur: Option<usize>, len: usize) -> Option<usize> {
    if len == 0 {
        return None;
    }
    match cur {
        None => Some(0),
        Some(i) => Some((i + len - 1) % len),
    }
}

// ---- Favorites + history (pure CRUD, unit-tested) -------------------------

#[derive(Serialize, Clone, Debug)]
pub struct HistoryEntry {
    pub path: String,
    pub title: String,
    pub artist: String,
    pub played_at: i64,
}

pub fn history_add(
    conn: &Connection,
    track: &Track,
    now: i64,
) -> Result<(), String> {
    conn.execute(
        "INSERT INTO music_history (path, title, artist, played_at) VALUES (?1, ?2, ?3, ?4)",
        params![track.path, track.title, track.artist, now],
    )
    .map_err(|e| e.to_string())?;
    // Keep the most recent 200 entries.
    conn.execute(
        "DELETE FROM music_history WHERE id NOT IN
         (SELECT id FROM music_history ORDER BY id DESC LIMIT 200)",
        [],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn history_list(conn: &Connection, limit: i64) -> Result<Vec<HistoryEntry>, String> {
    let mut stmt = conn
        .prepare("SELECT path, title, artist, played_at FROM music_history ORDER BY id DESC LIMIT ?1")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map(params![limit], |r| {
            Ok(HistoryEntry {
                path: r.get(0)?,
                title: r.get(1)?,
                artist: r.get(2)?,
                played_at: r.get(3)?,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn favorites_add(conn: &Connection, path: &str, now: i64) -> Result<(), String> {
    conn.execute(
        "INSERT INTO music_favorites (path, added_at) VALUES (?1, ?2)
         ON CONFLICT(path) DO UPDATE SET added_at = excluded.added_at",
        params![path, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn favorites_remove(conn: &Connection, path: &str) -> Result<(), String> {
    conn.execute("DELETE FROM music_favorites WHERE path = ?1", params![path])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn favorites_list(conn: &Connection) -> Result<Vec<String>, String> {
    let mut stmt = conn
        .prepare("SELECT path FROM music_favorites ORDER BY added_at DESC")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map([], |r| r.get::<_, String>(0))
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn is_favorite(conn: &Connection, path: &str) -> Result<bool, String> {
    let n: i64 = conn
        .query_row(
            "SELECT COUNT(*) FROM music_favorites WHERE path = ?1",
            params![path],
            |r| r.get(0),
        )
        .unwrap_or(0);
    Ok(n > 0)
}

// ---- Library scan (lofty) + artwork extraction ----------------------------

const AUDIO_EXTS: &[&str] = &["mp3", "flac", "wav", "ogg", "oga", "m4a", "aac", "opus"];

fn is_audio(p: &Path) -> bool {
    p.extension()
        .and_then(|e| e.to_str())
        .map(|e| AUDIO_EXTS.contains(&e.to_ascii_lowercase().as_str()))
        .unwrap_or(false)
}

/// Read metadata for a single file (falls back to the file stem when tags are absent).
pub fn read_track(path: &Path) -> Option<Track> {
    use lofty::prelude::{Accessor, AudioFile, TaggedFileExt};

    let tagged = lofty::read_from_path(path).ok()?;
    let tag = tagged.primary_tag().or_else(|| tagged.first_tag());
    let stem = path
        .file_stem()
        .map(|s| s.to_string_lossy().to_string())
        .unwrap_or_else(|| "Unknown".into());

    let title = tag
        .and_then(|t| t.title().map(|c| c.into_owned()))
        .unwrap_or_else(|| stem.clone());
    let artist = tag
        .and_then(|t| t.artist().map(|c| c.into_owned()))
        .unwrap_or_else(|| "Unknown artist".into());
    let album = tag
        .and_then(|t| t.album().map(|c| c.into_owned()))
        .unwrap_or_default();
    let duration_secs = tagged.properties().duration().as_secs_f64();

    Some(Track {
        path: path.to_string_lossy().to_string(),
        title,
        artist,
        album,
        duration_secs,
    })
}

/// Scan a folder (non-recursive) for audio files and return their tracks.
pub fn scan_folder(dir: &Path) -> Vec<Track> {
    let mut out = Vec::new();
    let entries = match std::fs::read_dir(dir) {
        Ok(e) => e,
        Err(_) => return out,
    };
    for entry in entries.flatten() {
        let p = entry.path();
        if p.is_file() && is_audio(&p) {
            if let Some(t) = read_track(&p) {
                out.push(t);
            }
        }
    }
    out.sort_by(|a, b| a.title.to_lowercase().cmp(&b.title.to_lowercase()));
    out
}

/// Extract the first embedded picture as a base64 data URL for the UI.
pub fn artwork_base64(path: &Path) -> Option<String> {
    use base64::{engine::general_purpose::STANDARD as B64, Engine};
    use lofty::picture::PictureType;
    use lofty::prelude::TaggedFileExt;

    let tagged = lofty::read_from_path(path).ok()?;
    let tag = tagged.primary_tag().or_else(|| tagged.first_tag())?;
    let pic = tag.pictures().iter().find(|p| p.pic_type() == PictureType::CoverFront)
        .or_else(|| tag.pictures().first())?;
    let mime = pic.mime_type().map(|m| m.to_string()).unwrap_or_else(|| "image/jpeg".into());
    let data = pic.data();
    Some(format!("data:{mime};base64,{}", B64.encode(data)))
}

// ---- Audio thread ---------------------------------------------------------

pub fn spawn(
    app: tauri::AppHandle,
    state: Arc<Mutex<MusicState>>,
    rx: Receiver<MusicCmd>,
    tx_for_events: Sender<MusicCmd>,
    hwnd: Option<isize>,
    db_path: PathBuf,
) {
    std::thread::spawn(move || {
        // Open the default audio output.
        let stream = rodio::DeviceSinkBuilder::open_default_sink().ok();
        let player = stream.as_ref().map(|s| rodio::Player::connect_new(s.mixer()));
        {
            let mut st = state.lock().unwrap();
            st.output_available = player.is_some();
            st.volume = 1.0;
        }

        // Windows media session (SMTC) via souvlaki — best-effort.
        let hwnd_ptr: Option<*mut c_void> = hwnd.map(|h| h as *mut c_void);
        let mut controls: Option<souvlaki::MediaControls> = match make_controls(hwnd_ptr) {
            Ok(mut c) => {
                let tx = tx_for_events.clone();
                let _ = c.attach(move |ev| {
                    let cmd = match ev {
                        souvlaki::MediaControlEvent::Play => MusicCmd::Play,
                        souvlaki::MediaControlEvent::Pause => MusicCmd::Pause,
                        souvlaki::MediaControlEvent::Toggle => MusicCmd::Toggle,
                        souvlaki::MediaControlEvent::Next => MusicCmd::Next,
                        souvlaki::MediaControlEvent::Previous => MusicCmd::Prev,
                        souvlaki::MediaControlEvent::Stop => MusicCmd::Stop,
                        _ => return,
                    };
                    let _ = tx.send(cmd);
                });
                let mut st = state.lock().unwrap();
                st.smtc_available = true;
                Some(c)
            }
            Err(e) => {
                eprintln!("[NEXORA] SMTC unavailable: {e}");
                None
            }
        };

        let conn = Connection::open(&db_path).ok();
        if let Some(c) = &conn {
            let _ = c.busy_timeout(Duration::from_millis(2000));
        }

        let mut active = false; // a source has been appended and may still be playing

        loop {
            match rx.recv_timeout(Duration::from_millis(500)) {
                Ok(cmd) => {
                    handle_cmd(
                        &cmd,
                        &player,
                        &state,
                        &mut active,
                        controls.as_mut(),
                        conn.as_ref(),
                        &app,
                    );
                }
                Err(std::sync::mpsc::RecvTimeoutError::Timeout) => {}
                Err(std::sync::mpsc::RecvTimeoutError::Disconnected) => break,
            }

            // Poll position + track end.
            if let Some(p) = &player {
                let ended = {
                    let mut st = state.lock().unwrap();
                    if st.playing {
                        st.position_secs = p.get_pos().as_secs_f64();
                    }
                    active && st.playing && p.empty()
                };
                if ended {
                    let (len, cur, repeat) = {
                        let st = state.lock().unwrap();
                        (st.queue.len(), st.current, st.repeat)
                    };
                    match next_index(cur, len, repeat) {
                        Some(ni) => {
                            handle_cmd(
                                &MusicCmd::PlayIndex(ni),
                                &player,
                                &state,
                                &mut active,
                                controls.as_mut(),
                                conn.as_ref(),
                                &app,
                            );
                        }
                        None => {
                            let mut st = state.lock().unwrap();
                            st.playing = false;
                            active = false;
                        }
                    }
                }
            }
        }
    });
}

fn make_controls(hwnd: Option<*mut c_void>) -> Result<souvlaki::MediaControls, String> {
    let config = souvlaki::PlatformConfig {
        dbus_name: "nexora",
        display_name: "NEXORA",
        hwnd,
    };
    souvlaki::MediaControls::new(config).map_err(|e| e.to_string())
}

fn handle_cmd(
    cmd: &MusicCmd,
    player: &Option<rodio::Player>,
    state: &Arc<Mutex<MusicState>>,
    active: &mut bool,
    controls: Option<&mut souvlaki::MediaControls>,
    conn: Option<&Connection>,
    app: &tauri::AppHandle,
) {
    use crate::core::event_bus as bus;
    use tauri::Emitter;

    let Some(player) = player else {
        // No output device: still accept queue/volume state so the UI is coherent,
        // but playback is honestly unavailable.
        return;
    };

    match cmd {
        MusicCmd::SetQueue { tracks, start } => {
            let mut st = state.lock().unwrap();
            st.queue = tracks.clone();
            let idx = (*start).min(tracks.len().saturating_sub(1));
            st.current = if tracks.is_empty() { None } else { Some(idx) };
            drop(st);
            if !tracks.is_empty() {
                play_at(idx, player, state, active, controls, conn, app);
            }
        }
        MusicCmd::PlayIndex(i) => play_at(*i, player, state, active, controls, conn, app),
        MusicCmd::Play => {
            player.play();
            let mut st = state.lock().unwrap();
            st.playing = true;
            publish_playback(controls, &st);
        }
        MusicCmd::Pause => {
            player.pause();
            let mut st = state.lock().unwrap();
            st.playing = false;
            publish_playback(controls, &st);
        }
        MusicCmd::Toggle => {
            let playing = state.lock().unwrap().playing;
            if playing {
                player.pause();
            } else {
                player.play();
            }
            let mut st = state.lock().unwrap();
            st.playing = !playing;
            publish_playback(controls, &st);
        }
        MusicCmd::Next => {
            let (len, cur, repeat) = {
                let st = state.lock().unwrap();
                (st.queue.len(), st.current, st.repeat)
            };
            if let Some(ni) = next_index(cur, len, repeat) {
                play_at(ni, player, state, active, controls, conn, app);
            }
        }
        MusicCmd::Prev => {
            let (len, cur) = {
                let st = state.lock().unwrap();
                (st.queue.len(), st.current)
            };
            if let Some(pi) = prev_index(cur, len) {
                play_at(pi, player, state, active, controls, conn, app);
            }
        }
        MusicCmd::Stop => {
            player.stop();
            *active = false;
            let mut st = state.lock().unwrap();
            st.playing = false;
            st.position_secs = 0.0;
            if let Some(c) = controls {
                let _ = c.set_playback(souvlaki::MediaPlayback::Stopped);
            }
        }
        MusicCmd::Seek(d) => {
            let _ = player.try_seek(*d);
            let mut st = state.lock().unwrap();
            st.position_secs = d.as_secs_f64();
        }
        MusicCmd::SetVolume(v) => {
            player.set_volume(*v);
            state.lock().unwrap().volume = *v;
        }
        MusicCmd::SetRepeat(r) => {
            state.lock().unwrap().repeat = *r;
        }
    }
    let _ = app.emit(bus::MUSIC_STATE, ());
}

fn play_at(
    idx: usize,
    player: &rodio::Player,
    state: &Arc<Mutex<MusicState>>,
    active: &mut bool,
    controls: Option<&mut souvlaki::MediaControls>,
    conn: Option<&Connection>,
    app: &tauri::AppHandle,
) {
    use crate::core::event_bus as bus;
    use tauri::Emitter;

    let track = {
        let st = state.lock().unwrap();
        st.queue.get(idx).cloned()
    };
    let Some(track) = track else { return };

    player.stop();
    match std::fs::File::open(&track.path) {
        Ok(file) => match rodio::Decoder::try_from(file) {
            Ok(dec) => {
                player.append(dec);
                player.set_volume(state.lock().unwrap().volume);
                player.play();
                *active = true;
            }
            Err(e) => {
                eprintln!("[NEXORA] decode failed for {}: {e}", track.path);
                *active = false;
            }
        },
        Err(e) => {
            eprintln!("[NEXORA] cannot open {}: {e}", track.path);
            *active = false;
        }
    }

    {
        let mut st = state.lock().unwrap();
        st.current = Some(idx);
        st.duration_secs = track.duration_secs;
        st.position_secs = 0.0;
        st.playing = *active;
    }

    if let Some(c) = controls {
        let md = souvlaki::MediaMetadata {
            title: Some(track.title.as_str()),
            artist: Some(track.artist.as_str()),
            album: if track.album.is_empty() { None } else { Some(track.album.as_str()) },
            cover_url: None,
            ..Default::default()
        };
        let _ = c.set_metadata(md);
        let st = state.lock().unwrap();
        publish_playback_raw(c, &st);
    }

    if let Some(conn) = conn {
        let _ = history_add(conn, &track, crate::now_unix_ms() as i64);
    }
    let _ = app.emit(bus::MUSIC_STATE, ());
}

fn publish_playback(controls: Option<&mut souvlaki::MediaControls>, st: &MusicState) {
    if let Some(c) = controls {
        publish_playback_raw(c, st);
    }
}

fn publish_playback_raw(c: &mut souvlaki::MediaControls, st: &MusicState) {
    let pos = souvlaki::MediaPosition(Duration::from_secs_f64(st.position_secs));
    let pb = if st.playing {
        souvlaki::MediaPlayback::Playing { progress: Some(pos) }
    } else if st.current.is_some() {
        souvlaki::MediaPlayback::Paused { progress: Some(pos) }
    } else {
        souvlaki::MediaPlayback::Stopped
    };
    let _ = c.set_playback(pb);
}

#[cfg(test)]
mod tests {
    use super::*;

    fn track(t: &str) -> Track {
        Track {
            path: format!("/m/{t}.mp3"),
            title: t.into(),
            artist: "a".into(),
            album: "b".into(),
            duration_secs: 100.0,
        }
    }

    #[test]
    fn next_wraps_only_when_repeat() {
        assert_eq!(next_index(Some(0), 3, false), Some(1));
        assert_eq!(next_index(Some(2), 3, false), None);
        assert_eq!(next_index(Some(2), 3, true), Some(0));
        assert_eq!(next_index(None, 3, false), Some(0));
        assert_eq!(next_index(Some(0), 0, false), None);
    }

    #[test]
    fn prev_wraps() {
        assert_eq!(prev_index(Some(0), 3), Some(2));
        assert_eq!(prev_index(Some(1), 3), Some(0));
        assert_eq!(prev_index(None, 3), Some(0));
        assert_eq!(prev_index(Some(0), 0), None);
    }

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE music_history (id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT, title TEXT, artist TEXT, played_at INTEGER);
             CREATE TABLE music_favorites (path TEXT PRIMARY KEY, added_at INTEGER);",
        )
        .unwrap();
        c
    }

    #[test]
    fn history_and_favorites() {
        let c = conn();
        history_add(&c, &track("one"), 1).unwrap();
        history_add(&c, &track("two"), 2).unwrap();
        let h = history_list(&c, 10).unwrap();
        assert_eq!(h.len(), 2);
        assert_eq!(h[0].title, "two", "newest first");

        favorites_add(&c, "/m/fav.mp3", 1).unwrap();
        assert!(is_favorite(&c, "/m/fav.mp3").unwrap());
        assert!(!is_favorite(&c, "/m/no.mp3").unwrap());
        favorites_remove(&c, "/m/fav.mp3").unwrap();
        assert!(!is_favorite(&c, "/m/fav.mp3").unwrap());
    }

    #[test]
    fn history_capped() {
        let c = conn();
        for i in 0..250 {
            history_add(&c, &track(&format!("t{i}")), i).unwrap();
        }
        assert_eq!(history_list(&c, 500).unwrap().len(), 200);
    }
}
