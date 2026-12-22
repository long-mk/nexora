// Typed event bus over Tauri events. Channel names mirror src-tauri/src/core/event_bus.rs.
// Small JSON payloads only; never broadcast binary data inline (plan §7).

import type { SystemMetrics } from "./types";

export const EVENTS = {
  systemTick: "system://tick",
  systemMetrics: "system://metrics-updated",
  settingsChanged: "settings://changed",
  modulesChanged: "modules://changed",
  islandState: "island://state",
  clipboardItemAdded: "clipboard://item-added",
  shelfChanged: "shelf://changed",
  musicState: "music://playback-state-changed",
  notificationReceived: "notifications://received",
  prodState: "productivity://state",
  screenshotAdded: "screenshot://added",
  dashboardTab: "dashboard://tab",
} as const;

export interface SystemTickPayload {
  nowUnixMs: number;
}

export interface ModulesChangedPayload {
  id: string;
  enabled: boolean;
}

export interface IslandStatePayload {
  expanded: boolean;
}

export type SystemMetricsPayload = SystemMetrics;
