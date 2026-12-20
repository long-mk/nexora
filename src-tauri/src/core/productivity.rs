//! Productivity (Phase 6): timer, pomodoro, notes, tasks, reminders.
//!
//! Notes/tasks/reminders are plain local SQLite CRUD (pure, unit-tested). The timer and
//! pomodoro are a shared in-memory state advanced by a 1 Hz background thread; when a timer
//! ends or a pomodoro phase flips or a reminder comes due, the thread raises a REAL
//! notification (into the notification center) — nothing is faked (plan §4.8).

use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use rusqlite::{params, Connection};
use serde::Serialize;
use tauri::{AppHandle, Emitter};

use crate::core::event_bus as bus;
use crate::core::notifications;

pub const DEFAULT_WORK_SECS: u32 = 25 * 60;
pub const DEFAULT_BREAK_SECS: u32 = 5 * 60;

#[derive(Serialize, Clone, Debug, Default)]
pub struct TimerInfo {
    pub running: bool,
    pub remaining_ms: i64,
    pub label: String,
    #[serde(skip)]
    pub end_at_ms: i64,
}

#[derive(Serialize, Clone, Debug)]
pub struct PomodoroInfo {
    pub running: bool,
    pub phase: String, // "work" | "break"
    pub remaining_ms: i64,
    pub work_secs: u32,
    pub break_secs: u32,
    pub completed: u32,
    #[serde(skip)]
    pub end_at_ms: i64,
    #[serde(skip)]
    pub session_started_at: i64,
}

impl Default for PomodoroInfo {
    fn default() -> Self {
        Self {
            running: false,
            phase: "work".into(),
            remaining_ms: (DEFAULT_WORK_SECS as i64) * 1000,
            work_secs: DEFAULT_WORK_SECS,
            break_secs: DEFAULT_BREAK_SECS,
            completed: 0,
            end_at_ms: 0,
            session_started_at: 0,
        }
    }
}

#[derive(Serialize, Clone, Debug, Default)]
pub struct ProdState {
    pub timer: TimerInfo,
    pub pomodoro: PomodoroInfo,
}

pub struct ProdCtl {
    pub state: Arc<Mutex<ProdState>>,
}

// ---- Pure helpers (unit-tested) -------------------------------------------

pub fn remaining_ms(end_at: i64, now: i64) -> i64 {
    (end_at - now).max(0)
}

/// The phase that follows the given one in a pomodoro cycle.
#[allow(dead_code)]
pub fn next_phase(phase: &str) -> &'static str {
    if phase == "work" {
        "break"
    } else {
        "work"
    }
}

// ---- Timer / pomodoro control (mutate state; used by commands + thread) ----

pub fn timer_start(s: &mut ProdState, seconds: i64, label: &str, now: i64) {
    let secs = seconds.max(0);
    s.timer = TimerInfo {
        running: true,
        remaining_ms: secs * 1000,
        label: label.to_string(),
        end_at_ms: now + secs * 1000,
    };
}

pub fn timer_pause(s: &mut ProdState, now: i64) {
    if s.timer.running {
        s.timer.remaining_ms = remaining_ms(s.timer.end_at_ms, now);
        s.timer.running = false;
        s.timer.end_at_ms = 0;
    }
}

pub fn timer_resume(s: &mut ProdState, now: i64) {
    if !s.timer.running && s.timer.remaining_ms > 0 {
        s.timer.end_at_ms = now + s.timer.remaining_ms;
        s.timer.running = true;
    }
}

pub fn timer_stop(s: &mut ProdState) {
    s.timer = TimerInfo::default();
}

pub fn pomodoro_start(s: &mut ProdState, now: i64) {
    if !s.pomodoro.running {
        let dur = if s.pomodoro.phase == "work" {
            s.pomodoro.work_secs
        } else {
            s.pomodoro.break_secs
        };
        s.pomodoro.end_at_ms = now + (dur as i64) * 1000;
        s.pomodoro.remaining_ms = (dur as i64) * 1000;
        s.pomodoro.running = true;
        if s.pomodoro.phase == "work" {
            s.pomodoro.session_started_at = now;
        }
    }
}

pub fn pomodoro_pause(s: &mut ProdState, now: i64) {
    if s.pomodoro.running {
        s.pomodoro.remaining_ms = remaining_ms(s.pomodoro.end_at_ms, now);
        s.pomodoro.running = false;
        s.pomodoro.end_at_ms = 0;
    }
}

pub fn pomodoro_reset(s: &mut ProdState) {
    s.pomodoro = PomodoroInfo::default();
}

pub fn pomodoro_set_durations(s: &mut ProdState, work: u32, brk: u32) {
    s.pomodoro.work_secs = work.max(1);
    s.pomodoro.break_secs = brk.max(1);
    if !s.pomodoro.running {
        let dur = if s.pomodoro.phase == "work" { work } else { brk };
        s.pomodoro.remaining_ms = (dur as i64) * 1000;
    }
}

// ---- Notes / tasks / reminders CRUD (pure, unit-tested) -------------------

#[derive(Serialize, Clone, Debug)]
pub struct Note {
    pub id: i64,
    pub body: String,
    pub pinned: bool,
    pub created_at: i64,
    pub updated_at: i64,
}

#[derive(Serialize, Clone, Debug)]
pub struct Task {
    pub id: i64,
    pub title: String,
    pub done: bool,
    pub priority: u8,
    pub due_at: Option<i64>,
    pub created_at: i64,
}

#[derive(Serialize, Clone, Debug)]
pub struct Reminder {
    pub id: i64,
    pub body: String,
    pub remind_at: i64,
    pub done: bool,
    pub sent: bool,
}

pub fn note_add(conn: &Connection, body: &str, now: i64) -> Result<i64, String> {
    if body.trim().is_empty() {
        return Err("note is empty".into());
    }
    conn.execute(
        "INSERT INTO notes (body, pinned, created_at, updated_at) VALUES (?1, 0, ?2, ?2)",
        params![body, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(conn.last_insert_rowid())
}

pub fn note_update(conn: &Connection, id: i64, body: &str, now: i64) -> Result<(), String> {
    conn.execute(
        "UPDATE notes SET body = ?1, updated_at = ?2 WHERE id = ?3",
        params![body, now, id],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn note_pin(conn: &Connection, id: i64, pinned: bool) -> Result<(), String> {
    conn.execute(
        "UPDATE notes SET pinned = ?1 WHERE id = ?2",
        params![pinned as i64, id],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn note_delete(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("DELETE FROM notes WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn note_list(conn: &Connection) -> Result<Vec<Note>, String> {
    let mut stmt = conn
        .prepare("SELECT id, body, pinned, created_at, updated_at FROM notes ORDER BY pinned DESC, updated_at DESC")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map([], |r| {
            Ok(Note {
                id: r.get(0)?,
                body: r.get(1)?,
                pinned: r.get::<_, i64>(2)? != 0,
                created_at: r.get(3)?,
                updated_at: r.get(4)?,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn task_add(conn: &Connection, title: &str, priority: u8, due_at: Option<i64>, now: i64) -> Result<i64, String> {
    if title.trim().is_empty() {
        return Err("task title is empty".into());
    }
    conn.execute(
        "INSERT INTO tasks (title, done, priority, due_at, created_at) VALUES (?1, 0, ?2, ?3, ?4)",
        params![title, priority as i64, due_at, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(conn.last_insert_rowid())
}

pub fn task_toggle(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("UPDATE tasks SET done = 1 - done WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn task_delete(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("DELETE FROM tasks WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn task_list(conn: &Connection) -> Result<Vec<Task>, String> {
    let mut stmt = conn
        .prepare("SELECT id, title, done, priority, due_at, created_at FROM tasks ORDER BY done ASC, priority DESC, id DESC")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map([], |r| {
            Ok(Task {
                id: r.get(0)?,
                title: r.get(1)?,
                done: r.get::<_, i64>(2)? != 0,
                priority: r.get::<_, i64>(3)? as u8,
                due_at: r.get(4)?,
                created_at: r.get(5)?,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn reminder_add(conn: &Connection, body: &str, remind_at: i64, now: i64) -> Result<i64, String> {
    if body.trim().is_empty() {
        return Err("reminder is empty".into());
    }
    conn.execute(
        "INSERT INTO reminders (body, remind_at, done, sent, created_at) VALUES (?1, ?2, 0, 0, ?3)",
        params![body, remind_at, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(conn.last_insert_rowid())
}

pub fn reminder_complete(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("UPDATE reminders SET done = 1 WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn reminder_delete(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("DELETE FROM reminders WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn reminder_list(conn: &Connection) -> Result<Vec<Reminder>, String> {
    let mut stmt = conn
        .prepare("SELECT id, body, remind_at, done, sent FROM reminders ORDER BY done ASC, remind_at ASC")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map([], |r| {
            Ok(Reminder {
                id: r.get(0)?,
                body: r.get(1)?,
                remind_at: r.get(2)?,
                done: r.get::<_, i64>(3)? != 0,
                sent: r.get::<_, i64>(4)? != 0,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

/// Pending reminders whose time has arrived (not done, not yet sent).
pub fn due_reminders(conn: &Connection, now: i64) -> Result<Vec<(i64, String)>, String> {
    let mut stmt = conn
        .prepare("SELECT id, body FROM reminders WHERE done = 0 AND sent = 0 AND remind_at <= ?1")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map(params![now], |r| Ok((r.get(0)?, r.get(1)?)))
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn mark_reminder_sent(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("UPDATE reminders SET sent = 1 WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn log_pomodoro_session(conn: &Connection, started_at: i64, ended_at: i64, work_secs: u32, completed: u32) -> Result<(), String> {
    conn.execute(
        "INSERT INTO pomodoro_sessions (started_at, ended_at, work_secs, completed) VALUES (?1, ?2, ?3, ?4)",
        params![started_at, ended_at, work_secs as i64, completed as i64],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

// ---- Background thread ----------------------------------------------------

pub fn spawn(app: AppHandle, ctl: Arc<ProdCtl>, db_path: PathBuf) {
    std::thread::spawn(move || {
        let conn = match Connection::open(&db_path) {
            Ok(c) => {
                let _ = c.busy_timeout(Duration::from_millis(2000));
                c
            }
            Err(e) => {
                eprintln!("[NEXORA] productivity db open failed: {e}");
                return;
            }
        };
        loop {
            std::thread::sleep(Duration::from_millis(1000));
            let now = crate::now_unix_ms() as i64;

            // Timer + pomodoro.
            let timer_done: Option<String>;
            let pomo_event: Option<&'static str>;
            let mut log: Option<(i64, i64, u32, u32)> = None;
            {
                let mut st = ctl.state.lock().unwrap();

                if st.timer.running && st.timer.end_at_ms > 0 {
                    let rem = remaining_ms(st.timer.end_at_ms, now);
                    if rem == 0 {
                        timer_done = Some(st.timer.label.clone());
                        st.timer = TimerInfo::default();
                    } else {
                        timer_done = None;
                        st.timer.remaining_ms = rem;
                    }
                } else {
                    timer_done = None;
                }

                if st.pomodoro.running && st.pomodoro.end_at_ms > 0 {
                    let rem = remaining_ms(st.pomodoro.end_at_ms, now);
                    if rem == 0 {
                        let finished = st.pomodoro.phase.clone();
                        if finished == "work" {
                            st.pomodoro.completed += 1;
                            log = Some((
                                st.pomodoro.session_started_at,
                                now,
                                st.pomodoro.work_secs,
                                st.pomodoro.completed,
                            ));
                            st.pomodoro.phase = "break".into();
                            let d = st.pomodoro.break_secs as i64;
                            st.pomodoro.end_at_ms = now + d * 1000;
                            st.pomodoro.remaining_ms = d * 1000;
                            pomo_event = Some("break");
                        } else {
                            st.pomodoro.phase = "work".into();
                            let d = st.pomodoro.work_secs as i64;
                            st.pomodoro.end_at_ms = now + d * 1000;
                            st.pomodoro.remaining_ms = d * 1000;
                            st.pomodoro.session_started_at = now;
                            pomo_event = Some("work");
                        }
                    } else {
                        pomo_event = None;
                        st.pomodoro.remaining_ms = rem;
                    }
                } else {
                    pomo_event = None;
                }
            }

            if let Some(label) = timer_done {
                let _ = notifications::notify(
                    &conn,
                    "timer",
                    &format!("Hết giờ: {label}"),
                    "Bộ đếm đã chạy xong.",
                    notifications::P_HIGH,
                    now,
                );
            }
            if let Some(p) = pomo_event {
                let (t, body) = if p == "break" {
                    ("Nghỉ giải lao", "Xong 1 hiệp làm việc — nghỉ tay nhé.")
                } else {
                    ("Bắt đầu làm việc", "Hết giờ nghỉ — quay lại tập trung.")
                };
                let _ = notifications::notify(&conn, "pomodoro", t, body, notifications::P_NORMAL, now);
            }
            if let Some((s, e, w, c)) = log {
                let _ = log_pomodoro_session(&conn, s, e, w, c);
            }

            // Reminders due.
            if let Ok(due) = due_reminders(&conn, now) {
                for (id, body) in due {
                    let _ = notifications::notify(
                        &conn,
                        "reminder",
                        "Nhắc nhở",
                        &body,
                        notifications::P_HIGH,
                        now,
                    );
                    let _ = mark_reminder_sent(&conn, id);
                }
            }

            let _ = app.emit(bus::PROD_STATE, ());
        }
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE notes (id INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT, pinned INTEGER DEFAULT 0, created_at INTEGER, updated_at INTEGER);
             CREATE TABLE tasks (id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT, done INTEGER DEFAULT 0, priority INTEGER DEFAULT 1, due_at INTEGER, created_at INTEGER);
             CREATE TABLE reminders (id INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT, remind_at INTEGER, done INTEGER DEFAULT 0, sent INTEGER DEFAULT 0, created_at INTEGER);",
        )
        .unwrap();
        c
    }

    #[test]
    fn timer_math_and_state() {
        let mut s = ProdState::default();
        timer_start(&mut s, 10, "tea", 1000);
        assert!(s.timer.running);
        assert_eq!(s.timer.end_at_ms, 11000);
        assert_eq!(remaining_ms(s.timer.end_at_ms, 5000), 6000);
        timer_pause(&mut s, 5000);
        assert!(!s.timer.running);
        assert_eq!(s.timer.remaining_ms, 6000);
        timer_resume(&mut s, 6000);
        assert_eq!(s.timer.end_at_ms, 12000);
    }

    #[test]
    fn pomodoro_cycles() {
        assert_eq!(next_phase("work"), "break");
        assert_eq!(next_phase("break"), "work");
        let mut s = ProdState::default();
        pomodoro_start(&mut s, 0);
        assert!(s.pomodoro.running);
        assert_eq!(s.pomodoro.phase, "work");
        assert_eq!(s.pomodoro.end_at_ms, (DEFAULT_WORK_SECS as i64) * 1000);
    }

    #[test]
    fn notes_tasks_reminders_crud() {
        let c = conn();
        let n = note_add(&c, "buy milk", 1).unwrap();
        assert_eq!(note_list(&c).unwrap().len(), 1);
        note_pin(&c, n, true).unwrap();
        assert!(note_list(&c).unwrap()[0].pinned);
        note_update(&c, n, "buy bread", 2).unwrap();
        assert_eq!(note_list(&c).unwrap()[0].body, "buy bread");
        note_delete(&c, n).unwrap();
        assert!(note_list(&c).unwrap().is_empty());

        let t = task_add(&c, "ship phase 6", 2, Some(999), 1).unwrap();
        task_toggle(&c, t).unwrap();
        assert!(task_list(&c).unwrap()[0].done);

        reminder_add(&c, "standup", 500, 1).unwrap();
        reminder_add(&c, "later", 9000, 1).unwrap();
        let due = due_reminders(&c, 1000).unwrap();
        assert_eq!(due.len(), 1, "only the past-due one");
        assert_eq!(due[0].1, "standup");
        mark_reminder_sent(&c, due[0].0).unwrap();
        assert_eq!(due_reminders(&c, 2000).unwrap().len(), 0, "sent not re-fired");
    }

    #[test]
    fn empty_inputs_rejected() {
        let c = conn();
        assert!(note_add(&c, "   ", 1).is_err());
        assert!(task_add(&c, "", 1, None, 1).is_err());
        assert!(reminder_add(&c, "", 1, 1).is_err());
    }
}
