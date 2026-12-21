import { api } from "../api";
import type { AppFlags, AppSettings, IslandSize } from "../types";

class SettingsStore {
  settings = $state<AppSettings>({
    theme: "dark",
    accent: "#8B7CFF",
    island_size: "medium",
    island_edge: "top",
  });
  flags = $state<AppFlags>({
    hide_on_fullscreen: false,
    start_minimized: false,
    first_run_done: false,
  });
  ready = $state(false);

  async load() {
    try {
      this.settings = await api.getSettings();
      this.flags = await api.getAppFlags();
    } catch (err) {
      console.error("[NEXORA] settings load failed", err);
    } finally {
      this.apply();
      this.ready = true;
    }
  }

  apply() {
    const root = document.documentElement;
    root.dataset.theme = this.settings.theme;
    root.style.setProperty("--nx-accent", this.settings.accent);
  }

  async setTheme(theme: AppSettings["theme"]) {
    this.settings = { ...this.settings, theme };
    this.apply();
    await api.setSetting("theme", theme);
  }

  async toggleTheme() {
    await this.setTheme(this.settings.theme === "dark" ? "light" : "dark");
  }

  async setAccent(accent: string) {
    this.settings = { ...this.settings, accent };
    this.apply();
    await api.setSetting("accent", accent);
  }

  // Persists the island size; the caller applies the window resize (avoids a
  // settings <-> island circular import).
  async setIslandSize(island_size: IslandSize) {
    this.settings = { ...this.settings, island_size };
    await api.setSetting("island_size", island_size);
  }

  async setIslandEdge(island_edge: AppSettings["island_edge"]) {
    this.settings = { ...this.settings, island_edge };
    await api.setSetting("island_edge", island_edge);
  }

  async setFlag(key: keyof AppFlags, value: boolean) {
    this.flags = { ...this.flags, [key]: value };
    await api.setAppFlag(key, value);
  }

  /** Reload from backend after a reset/clear so the UI reflects persisted truth. */
  async reload() {
    this.settings = await api.getSettings();
    this.flags = await api.getAppFlags();
    this.apply();
  }
}

export const settings = new SettingsStore();
