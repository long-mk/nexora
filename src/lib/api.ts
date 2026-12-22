// Typed wrapper over Tauri IPC. Mirrors the #[tauri::command] functions in
// src-tauri/src/commands/mod.rs. Parameter names are single words so no
// camelCase↔snake_case conversion is needed.

import { invoke } from "@tauri-apps/api/core";
import type {
  AppFlags,
  AppSettings,
  AudioDevices,
  ClipboardImageData,
  ClipboardItem,
  ClearResult,
  DataInfo,
  HistoryEntry,
  HotkeyInfo,
  IslandActivity,
  IslandSection,
  IslandSize,
  ModuleInfo,
  MusicState,
  Notification,
  HardwareInfo,
  Note,
  ProdState,
  Reminder,
  ScreenshotItem,
  Setting,
  Task,
  ShelfItem,
  ShelfResult,
  SystemInfo,
  SystemMetrics,
  Track,
  VolumeInfo,
} from "./types";

export const api = {
  appVersion: () => invoke<string>("app_version"),
  systemInfo: () => invoke<SystemInfo>("system_info"),
  getSystemMetrics: () => invoke<SystemMetrics | null>("get_system_metrics"),

  getSettings: () => invoke<AppSettings>("get_settings"),
  setSetting: (key: string, value: string) =>
    invoke<Setting>("set_setting", { key, value }),
  setIslandSize: (size: IslandSize) =>
    invoke<Setting>("set_setting", { key: "island_size", value: size }),

  getAppFlags: () => invoke<AppFlags>("get_app_flags"),
  setAppFlag: (key: keyof AppFlags, value: boolean) =>
    invoke<Setting>("set_app_flag", { key, value: value ? "true" : "false" }),

  listModules: () => invoke<ModuleInfo[]>("list_modules"),
  setModuleEnabled: (id: string, enabled: boolean) =>
    invoke<ModuleInfo[]>("set_module_enabled", { id, enabled }),

  getHotkeys: () => invoke<HotkeyInfo>("get_hotkeys"),
  setHotkey: (slot: "island" | "dashboard", combo: string) =>
    invoke<HotkeyInfo>("set_hotkey", { slot, combo }),

  openDashboard: () => invoke<void>("open_dashboard"),
  toggleDashboard: () => invoke<void>("toggle_dashboard"),
  repositionIsland: (edge: string) => invoke<void>("reposition_island", { edge }),
  toggleIsland: () => invoke<void>("toggle_island"),
  islandResize: (width: number, height: number, edge: string) =>
    invoke<void>("island_resize", { width, height, edge }),
  islandSnap: () => invoke<string | null>("island_snap"),

  resetSettings: () => invoke<AppSettings>("reset_settings"),
  clearData: () => invoke<ClearResult>("clear_data"),
  dataInfo: () => invoke<DataInfo>("data_info"),

  // Quick Settings (Phase 2b)
  qsGetVolume: () => invoke<VolumeInfo>("qs_get_volume"),
  qsSetVolume: (level: number) => invoke<VolumeInfo>("qs_set_volume", { level }),
  qsSetMute: (muted: boolean) => invoke<VolumeInfo>("qs_set_mute", { muted }),
  qsGetDevices: () => invoke<AudioDevices>("qs_get_devices"),
  openSettingsPage: (page: string) => invoke<void>("open_settings_page", { page }),

  // Clipboard (Phase 5)
  clipboardList: (query?: string, limit?: number) =>
    invoke<ClipboardItem[]>("clipboard_list", { query: query ?? null, limit: limit ?? null }),
  clipboardPin: (id: number, pinned: boolean) =>
    invoke<void>("clipboard_pin", { id, pinned }),
  clipboardDelete: (id: number) => invoke<void>("clipboard_delete", { id }),
  clipboardClear: (keepPinned: boolean) =>
    invoke<void>("clipboard_clear", { keepPinned }),
  clipboardImageData: (id: number) =>
    invoke<ClipboardImageData | null>("clipboard_image_data", { id }),
  clipboardCopy: (id: number) => invoke<void>("clipboard_copy", { id }),
  clipboardGetPaused: () => invoke<boolean>("clipboard_get_paused"),
  clipboardSetPaused: (paused: boolean) =>
    invoke<void>("clipboard_set_paused", { paused }),

  // File Shelf (Phase 5)
  shelfAdd: (paths: string[]) => invoke<ShelfResult>("shelf_add", { paths }),
  shelfList: () => invoke<ShelfItem[]>("shelf_list"),
  shelfRemove: (id: number) => invoke<void>("shelf_remove", { id }),
  shelfClear: () => invoke<void>("shelf_clear"),
  shelfSetGroup: (id: number, group: string) =>
    invoke<void>("shelf_set_group", { id, group }),
  shelfOpen: (id: number) => invoke<void>("shelf_open", { id }),
  shelfReveal: (id: number) => invoke<void>("shelf_reveal", { id }),

  // Island arbitration (Phase 7)
  islandActivity: () => invoke<IslandActivity>("island_activity"),
  islandSection: () => invoke<IslandSection>("island_section"),

  // Music (Phase 3)
  musicScan: (dir: string) => invoke<Track[]>("music_scan", { dir }),
  musicState: () => invoke<MusicState>("music_state"),
  musicPlayQueue: (tracks: Track[], start: number) =>
    invoke<void>("music_play_queue", { tracks, start }),
  musicPlayIndex: (index: number) => invoke<void>("music_play_index", { index }),
  musicPlay: () => invoke<void>("music_play"),
  musicPause: () => invoke<void>("music_pause"),
  musicToggle: () => invoke<void>("music_toggle"),
  musicNext: () => invoke<void>("music_next"),
  musicPrev: () => invoke<void>("music_prev"),
  musicStop: () => invoke<void>("music_stop"),
  musicSeek: (seconds: number) => invoke<void>("music_seek", { seconds }),
  musicSetVolume: (volume: number) => invoke<void>("music_set_volume", { volume }),
  musicSetRepeat: (repeat: boolean) => invoke<void>("music_set_repeat", { repeat }),
  musicArtwork: (path: string) => invoke<string | null>("music_artwork", { path }),
  musicHistory: (limit?: number) =>
    invoke<HistoryEntry[]>("music_history", { limit: limit ?? null }),
  musicFavorites: () => invoke<string[]>("music_favorites"),
  musicFavoriteToggle: (path: string, fav: boolean) =>
    invoke<void>("music_favorite_toggle", { path, fav }),

  // Notifications (Phase 4)
  notificationsList: (includeDismissed?: boolean) =>
    invoke<Notification[]>("notifications_list", {
      includeDismissed: includeDismissed ?? null,
    }),
  notificationsUnread: () => invoke<number>("notifications_unread"),
  notificationsMarkRead: (id: number) => invoke<void>("notifications_mark_read", { id }),
  notificationsMarkAllRead: () => invoke<void>("notifications_mark_all_read"),
  notificationsDismiss: (id: number) => invoke<void>("notifications_dismiss", { id }),
  notificationsClear: () => invoke<void>("notifications_clear"),
  notificationsDndGet: () => invoke<boolean>("notifications_dnd_get"),
  notificationsDndSet: (dnd: boolean) => invoke<void>("notifications_dnd_set", { dnd }),

  // Hardware HUD (Phase 4)
  hardwareSummary: () => invoke<HardwareInfo>("hardware_summary"),

  // Productivity (Phase 6)
  prodState: () => invoke<ProdState>("prod_state"),
  timerStart: (seconds: number, label: string) =>
    invoke<void>("timer_start", { seconds, label }),
  timerPause: () => invoke<void>("timer_pause"),
  timerResume: () => invoke<void>("timer_resume"),
  timerStop: () => invoke<void>("timer_stop"),
  pomodoroStart: () => invoke<void>("pomodoro_start"),
  pomodoroPause: () => invoke<void>("pomodoro_pause"),
  pomodoroReset: () => invoke<void>("pomodoro_reset"),
  pomodoroSet: (work: number, brk: number) => invoke<void>("pomodoro_set", { work, brk }),
  notesList: () => invoke<Note[]>("notes_list"),
  notesAdd: (body: string) => invoke<number>("notes_add", { body }),
  notesUpdate: (id: number, body: string) => invoke<void>("notes_update", { id, body }),
  notesPin: (id: number, pinned: boolean) => invoke<void>("notes_pin", { id, pinned }),
  notesDelete: (id: number) => invoke<void>("notes_delete", { id }),
  tasksList: () => invoke<Task[]>("tasks_list"),
  tasksAdd: (title: string, priority?: number, dueAt?: number | null) =>
    invoke<number>("tasks_add", { title, priority: priority ?? null, dueAt: dueAt ?? null }),
  tasksToggle: (id: number) => invoke<void>("tasks_toggle", { id }),
  tasksDelete: (id: number) => invoke<void>("tasks_delete", { id }),
  remindersList: () => invoke<Reminder[]>("reminders_list"),
  remindersAdd: (body: string, remindAt: number) =>
    invoke<number>("reminders_add", { body, remindAt }),
  remindersComplete: (id: number) => invoke<void>("reminders_complete", { id }),
  remindersDelete: (id: number) => invoke<void>("reminders_delete", { id }),

  // Screen Tools (mirror mode: reads the OS Screenshots folder)
  stList: () => invoke<ScreenshotItem[]>("st_list"),
  stScreenshotsDir: () => invoke<string>("st_screenshots_dir"),
  stImage: (path: string) => invoke<string | null>("st_image", { path }),
  stThumb: (path: string, maxW = 420) => invoke<string | null>("st_thumb", { path, maxW }),
  stTrash: (path: string) => invoke<void>("st_trash", { path }),
  stImport: (path: string) => invoke<void>("st_import", { path }),
  stGetRetentionDays: () => invoke<number>("st_get_retention_days"),
  stSetRetentionDays: (days: number) => invoke<void>("st_set_retention_days", { days }),

  // Island section visibility now follows Modules; open a specific Dashboard tab from the Island.
  openDashboardTab: (tab: string) => invoke<void>("open_dashboard_tab", { tab }),
};
