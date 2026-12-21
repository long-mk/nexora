//! Island activity arbitration (Phase 7, partial).
//!
//! Several modules may want to surface on the Dynamic Island at once (clock, a fresh
//! clipboard copy, a system alert, later now-playing / timer / notification). This module
//! turns those signals into ranked candidates and picks exactly ONE winner, so the Island
//! never shows conflicting states (plan §7 gate: "no conflicting Island states").
//!
//! Higher `priority` wins. The helpers are pure so they are unit-tested; the command
//! gathers live signals (module enable state, metrics, last clipboard row) and feeds them.

use serde::Serialize;

#[derive(Serialize, Clone, Debug, PartialEq)]
pub struct IslandActivity {
    pub kind: String,
    pub label: String,
    pub detail: Option<String>,
    pub priority: u8,
}

pub const P_IDLE: u8 = 0;
pub const P_CLIPBOARD: u8 = 30;
pub const P_NOTIFICATION: u8 = 35;
pub const P_NOWPLAYING: u8 = 40;
pub const P_TIMER: u8 = 45;
pub const P_SYSTEM_ALERT: u8 = 50;

/// A clipboard copy counts as "recent" for this long (ms).
pub const CLIPBOARD_WINDOW_MS: i64 = 8_000;
/// CPU % at/above which a system alert is raised.
pub const CPU_ALERT_THRESHOLD: f32 = 90.0;

pub fn idle() -> IslandActivity {
    IslandActivity {
        kind: "idle".into(),
        label: "Đồng hồ".into(),
        detail: None,
        priority: P_IDLE,
    }
}

/// Clipboard candidate: only when the module is enabled and a copy happened within the
/// recency window. `kind` is "text" | "image"; `text` is the stored text (if any).
pub fn clipboard_candidate(
    enabled: bool,
    kind: &str,
    text: Option<&str>,
    age_ms: i64,
) -> Option<IslandActivity> {
    if !enabled || age_ms < 0 || age_ms > CLIPBOARD_WINDOW_MS {
        return None;
    }
    let detail = if kind == "image" {
        "Ảnh vừa copy".to_string()
    } else {
        preview(text.unwrap_or(""))
    };
    Some(IslandActivity {
        kind: "clipboard".into(),
        label: "Clipboard".into(),
        detail: Some(detail),
        priority: P_CLIPBOARD,
    })
}

/// Notification candidate: when the Notifications module is enabled, not DND, and there
/// is an unread notification.
pub fn notification_candidate(
    enabled: bool,
    dnd: bool,
    title: Option<&str>,
) -> Option<IslandActivity> {
    if !enabled || dnd {
        return None;
    }
    let title = title?;
    Some(IslandActivity {
        kind: "notification".into(),
        label: "Thông báo".into(),
        detail: Some(preview(title)),
        priority: P_NOTIFICATION,
    })
}

/// Now-playing candidate: only when the Music module is enabled and a track is playing.
pub fn now_playing_candidate(
    enabled: bool,
    playing: bool,
    title: &str,
    artist: &str,
) -> Option<IslandActivity> {
    if !enabled || !playing {
        return None;
    }
    let detail = if artist.is_empty() {
        preview(title)
    } else {
        preview(&format!("{title} — {artist}"))
    };
    Some(IslandActivity {
        kind: "now-playing".into(),
        label: "Đang phát".into(),
        detail: Some(detail),
        priority: P_NOWPLAYING,
    })
}

/// Timer candidate: when the Productivity module is enabled and a timer or pomodoro is
/// running. `remaining_ms` is formatted mm:ss.
pub fn timer_candidate(enabled: bool, running: bool, label: &str, remaining_ms: i64) -> Option<IslandActivity> {
    if !enabled || !running {
        return None;
    }
    let total = (remaining_ms / 1000).max(0);
    let mm = total / 60;
    let ss = total % 60;
    Some(IslandActivity {
        kind: "timer".into(),
        label: label.to_string(),
        detail: Some(format!("{mm}:{ss:02}")),
        priority: P_TIMER,
    })
}

/// System alert candidate: only when the module is enabled and CPU is at/above threshold.
pub fn system_alert_candidate(enabled: bool, cpu_percent: f32) -> Option<IslandActivity> {
    if !enabled || !(cpu_percent >= CPU_ALERT_THRESHOLD) {
        return None;
    }
    Some(IslandActivity {
        kind: "system-alert".into(),
        label: "Hiệu năng".into(),
        detail: Some(format!("CPU {:.0}%", cpu_percent)),
        priority: P_SYSTEM_ALERT,
    })
}

/// Pick the highest-priority candidate. Ties keep the first occurrence (stable).
pub fn arbitrate(candidates: &[IslandActivity]) -> IslandActivity {
    let mut best = candidates.first().cloned().unwrap_or_else(idle);
    for c in candidates.iter().skip(1) {
        if c.priority > best.priority {
            best = c.clone();
        }
    }
    best
}

/// Collapse to a single short line, capped length — never dumps full clipboard content.
fn preview(s: &str) -> String {
    let one_line: String = s.chars().take(120).collect::<String>().replace(['\n', '\r'], " ");
    let one_line = one_line.trim();
    if one_line.chars().count() > 48 {
        let cut: String = one_line.chars().take(47).collect();
        format!("{cut}…")
    } else {
        one_line.to_string()
    }
}

/// Decide which Island section to feature, given already-gated booleans
/// (each flag = module enabled AND its condition true). Priority high→low:
/// music > pomodoro > notifications > clipboard > shelf > system-alert > idle.
pub fn section_pick(music: bool, pomodoro: bool, notification: bool, clipboard: bool, shelf: bool, system_alert: bool) -> &'static str {
    if music {
        "music"
    } else if pomodoro {
        "pomodoro"
    } else if notification {
        "notifications"
    } else if clipboard {
        "clipboard"
    } else if shelf {
        "shelf"
    } else if system_alert {
        "system"
    } else {
        "idle"
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn empty_falls_back_to_idle() {
        assert_eq!(arbitrate(&[]), idle());
    }

    #[test]
    fn section_priority_order() {
        assert_eq!(section_pick(true, true, true, true, true, true), "music");
        assert_eq!(section_pick(false, true, true, true, true, true), "pomodoro");
        assert_eq!(section_pick(false, false, true, true, true, true), "notifications");
        assert_eq!(section_pick(false, false, false, true, true, true), "clipboard");
        assert_eq!(section_pick(false, false, false, false, true, true), "shelf");
        assert_eq!(section_pick(false, false, false, false, false, true), "system");
        assert_eq!(section_pick(false, false, false, false, false, false), "idle");
    }

    #[test]
    fn system_alert_beats_clipboard_beats_idle() {
        let cands = vec![
            idle(),
            clipboard_candidate(true, "text", Some("hello world"), 1000).unwrap(),
            system_alert_candidate(true, 95.0).unwrap(),
        ];
        assert_eq!(arbitrate(&cands).kind, "system-alert");
    }

    #[test]
    fn now_playing_beats_clipboard_but_loses_to_alert() {
        let np = now_playing_candidate(true, true, "Song", "Artist").unwrap();
        let clip = clipboard_candidate(true, "text", Some("x"), 500).unwrap();
        assert_eq!(arbitrate(&[idle(), clip, np.clone()]).kind, "now-playing");
        let alert = system_alert_candidate(true, 95.0).unwrap();
        assert_eq!(arbitrate(&[idle(), np, alert]).kind, "system-alert");
    }

    #[test]
    fn now_playing_requires_playing_and_enabled() {
        assert!(now_playing_candidate(false, true, "a", "b").is_none());
        assert!(now_playing_candidate(true, false, "a", "b").is_none());
        assert!(now_playing_candidate(true, true, "a", "b").is_some());
    }

    #[test]
    fn clipboard_beats_idle_when_recent() {
        let cands = vec![
            idle(),
            clipboard_candidate(true, "text", Some("copied snippet"), 2000).unwrap(),
        ];
        let w = arbitrate(&cands);
        assert_eq!(w.kind, "clipboard");
        assert_eq!(w.detail.as_deref(), Some("copied snippet"));
    }

    #[test]
    fn stale_or_disabled_clipboard_is_not_a_candidate() {
        assert!(clipboard_candidate(false, "text", Some("x"), 100).is_none());
        assert!(clipboard_candidate(true, "text", Some("x"), CLIPBOARD_WINDOW_MS + 1).is_none());
        assert!(clipboard_candidate(true, "text", Some("x"), -5).is_none());
    }

    #[test]
    fn system_alert_requires_threshold() {
        assert!(system_alert_candidate(true, 89.9).is_none());
        assert!(system_alert_candidate(false, 99.0).is_none());
        assert!(system_alert_candidate(true, 90.0).is_some());
    }

    #[test]
    fn notification_rules() {
        assert!(notification_candidate(true, true, Some("x")).is_none(), "dnd suppresses");
        assert!(notification_candidate(false, false, Some("x")).is_none(), "disabled");
        assert!(notification_candidate(true, false, None).is_none(), "no unread");
        let n = notification_candidate(true, false, Some("Battery low")).unwrap();
        assert_eq!(n.kind, "notification");
        let clip = clipboard_candidate(true, "text", Some("c"), 100).unwrap();
        let np = now_playing_candidate(true, true, "t", "a").unwrap();
        assert_eq!(arbitrate(&[idle(), clip, n.clone()]).kind, "notification");
        assert_eq!(arbitrate(&[idle(), n, np]).kind, "now-playing");
    }

    #[test]
    fn timer_candidate_rules() {
        assert!(timer_candidate(true, false, "Timer", 1000).is_none(), "not running");
        assert!(timer_candidate(false, true, "Timer", 1000).is_none(), "disabled");
        let t = timer_candidate(true, true, "Pomodoro", 65_000).unwrap();
        assert_eq!(t.kind, "timer");
        assert_eq!(t.detail.as_deref(), Some("1:05"));
        // timer (45) beats now-playing (40) but loses to system-alert (50)
        let np = now_playing_candidate(true, true, "a", "b").unwrap();
        let alert = system_alert_candidate(true, 95.0).unwrap();
        assert_eq!(arbitrate(&[idle(), np.clone(), t.clone()]).kind, "timer");
        assert_eq!(arbitrate(&[idle(), t, alert]).kind, "system-alert");
    }

    #[test]
    fn preview_truncates_and_collapses() {
        let long = "line1\nline2 ".repeat(20);
        let p = preview(&long);
        assert!(p.chars().count() <= 48, "preview too long: {}", p.chars().count());
        assert!(!p.contains('\n'));
    }
}
