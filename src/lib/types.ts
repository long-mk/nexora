// Shared types — kept aligned with the Rust structs in src-tauri/src/commands
// and src-tauri/src/core/module_registry.rs (plan §10 rule 6).

export type ModuleStatus = "foundation" | "planned";

export interface ModuleInfo {
  id: string;
  name: string;
  phase: number;
  status: ModuleStatus;
  default_enabled: boolean;
  enabled: boolean;
}

export type IslandSize = "small" | "medium" | "large";

export interface AppSettings {
  theme: "dark" | "light";
  accent: string;
  island_size: IslandSize;
  island_edge: "top" | "bottom" | "left" | "right";
}

export interface AppFlags {
  hide_on_fullscreen: boolean;
  start_minimized: boolean;
  first_run_done: boolean;
}

export interface IslandActivity {
  kind: "idle" | "clipboard" | "system-alert" | "now-playing" | "notification" | "timer";
  label: string;
  detail: string | null;
  priority: number;
}

export interface IslandSection {
  active: string;
  available: string[];
}

export interface TimerInfo {
  running: boolean;
  remaining_ms: number;
  label: string;
}

export interface PomodoroInfo {
  running: boolean;
  phase: "work" | "break";
  remaining_ms: number;
  work_secs: number;
  break_secs: number;
  completed: number;
}

export interface ProdState {
  timer: TimerInfo;
  pomodoro: PomodoroInfo;
}

export interface Note {
  id: number;
  body: string;
  pinned: boolean;
  created_at: number;
  updated_at: number;
}

export interface Task {
  id: number;
  title: string;
  done: boolean;
  priority: number;
  due_at: number | null;
  created_at: number;
}

export interface Reminder {
  id: number;
  body: string;
  remind_at: number;
  done: boolean;
  sent: boolean;
}

export interface ScreenshotItem {
  id: number;
  path: string;
  width: number;
  height: number;
  created_at: number;
  ocr_text: string | null;
  ocr_lang: string | null;
}

export interface HotkeyInfo {
  island: string;
  dashboard: string;
}

export interface DataInfo {
  dir: string;
  db_path: string;
  size_bytes: number;
}

export interface ClearResult {
  ok: boolean;
  message: string;
}

export interface SystemInfo {
  os: string;
  arch: string;
  app_version: string;
  now_unix_ms: number;
  metrics_available: boolean;
}

export interface BatteryInfo {
  has_battery: boolean;
  percent: number | null;
  charging: boolean;
}

export interface SystemMetrics {
  cpu_percent: number;
  mem_total_bytes: number;
  mem_used_bytes: number;
  disk_total_bytes: number;
  disk_avail_bytes: number;
  net_down_bps: number;
  net_up_bps: number;
  battery: BatteryInfo;
  sample_unix_ms: number;
}

export interface VolumeInfo {
  available: boolean;
  level: number;
  muted: boolean;
  error: string | null;
}

export interface AudioDevices {
  has_output: boolean;
  has_input: boolean;
  switchable: boolean;
}

export interface ClipboardItem {
  id: number;
  kind: "text" | "image";
  text: string | null;
  image_w: number | null;
  image_h: number | null;
  pinned: boolean;
  created_at: number;
}

export interface ClipboardImageData {
  base64: string;
  width: number;
  height: number;
}

export interface ShelfItem {
  id: number;
  path: string;
  name: string;
  size: number;
  group: string;
  added_at: number;
}

export interface ShelfResult {
  added: ShelfItem[];
  skipped: number;
}

export interface Track {
  path: string;
  title: string;
  artist: string;
  album: string;
  duration_secs: number;
}

export interface MusicState {
  queue: Track[];
  current: number | null;
  playing: boolean;
  position_secs: number;
  duration_secs: number;
  volume: number;
  repeat: boolean;
  output_available: boolean;
  smtc_available: boolean;
}

export interface HistoryEntry {
  path: string;
  title: string;
  artist: string;
  played_at: number;
}

export interface Notification {
  id: number;
  source: string;
  title: string;
  body: string;
  priority: number;
  created_at: number;
  read: boolean;
  dismissed: boolean;
}

export interface AudioDevice {
  name: string;
  input: boolean;
  output: boolean;
}

export interface DisplayInfo {
  name: string;
  width: number;
  height: number;
  scale: number;
  primary: boolean;
}

export interface DiskInfo {
  mount: string;
  total_bytes: number;
  available_bytes: number;
}

export interface NetIf {
  name: string;
}

export interface HardwareInfo {
  battery: BatteryInfo;
  audio: AudioDevice[];
  displays: DisplayInfo[];
  disks: DiskInfo[];
  network: NetIf[];
  usb_bluetooth: string;
}

export interface Setting {
  key: string;
  value: string;
}

export type IslandState = "mini" | "expanded";
