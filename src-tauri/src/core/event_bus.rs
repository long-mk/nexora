//! Typed event bus.
//!
//! NEXORA uses Tauri's native event system as the transport. This module centralises
//! the channel names so the Rust and TypeScript sides stay in sync (see
//! `src/lib/eventBus.ts`). Events are small JSON payloads; large/binary data must be
//! referenced by path or cache id, never broadcast inline (master plan §7).

/// 1 Hz heartbeat carrying `{ nowUnixMs }`. Drives the Island clock.
pub const SYSTEM_TICK: &str = "system://tick";

/// Emitted when persisted settings change: `{ key, value }`.
pub const SETTINGS_CHANGED: &str = "settings://changed";

/// Emitted when a module's enabled state changes: `{ id, enabled }`.
pub const MODULES_CHANGED: &str = "modules://changed";

/// Emitted when the Island should expand/collapse from the backend: `{ expanded }`.
#[allow(dead_code)]
pub const ISLAND_STATE: &str = "island://state";

/// Emitted ~1.5 s with a full `SystemMetrics` snapshot (real OS values only).
pub const METRICS_UPDATED: &str = "system://metrics-updated";

/// Emitted when a new clipboard item is captured: `{ id, kind }`.
pub const CLIPBOARD_ITEM_ADDED: &str = "clipboard://item-added";

/// Emitted when the file shelf changes (add/remove/clear/group): `{ }`.
pub const SHELF_CHANGED: &str = "shelf://changed";

/// Emitted when the music player state changes (play/pause/track/volume): `{ }`.
pub const MUSIC_STATE: &str = "music://playback-state-changed";

/// Emitted when a new notification is raised: `{ source }`.
pub const NOTIFICATION_NEW: &str = "notifications://received";

/// Emitted ~1 Hz with the current timer/pomodoro state: `{ }`.
pub const PROD_STATE: &str = "productivity://state";

/// Emitted to ask the Dashboard window to switch to a tab: `{ tab }`.
pub const DASHBOARD_TAB: &str = "dashboard://tab";

// Reserved for later phases (documented here so the bus contract is stable):
//   music://playback-state-changed   (Phase 3)
//   system://metrics-updated         (Phase 2)
//   notifications://received         (Phase 4)
//   clipboard://item-added           (Phase 5)
//   hardware://device-changed        (Phase 4)
