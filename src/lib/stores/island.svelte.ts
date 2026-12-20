import { api } from "../api";
import { settings } from "./settings.svelte";
import type { IslandActivity, IslandSize } from "../types";

// Window sizes (logical px) per island-size preset: [width, height].
const PRESETS: Record<IslandSize, { mini: [number, number]; exp: [number, number] }> = {
  small: { mini: [300, 52], exp: [320, 340] },
  medium: { mini: [380, 64], exp: [380, 380] },
  large: { mini: [470, 72], exp: [470, 440] },
};

class IslandStore {
  state = $state<"mini" | "expanded">("mini");
  now = $state<number>(Date.now());
  activity = $state<IslandActivity | null>(null);

  setNow(ms: number) {
    this.now = ms;
  }

  private preset() {
    return PRESETS[settings.settings.island_size] ?? PRESETS.medium;
  }

  /** Ask the backend which single activity to feature (arbitration). */
  async refreshActivity() {
    try {
      this.activity = await api.islandActivity();
    } catch {
      /* keep last; non-Tauri preview leaves it null */
    }
  }

  async expand() {
    if (this.state === "expanded") return;
    this.state = "expanded";
    const [w, h] = this.preset().exp;
    try {
      await api.islandResize(w, h);
    } catch {
      /* window may be non-resizable in some contexts; UI state still updates */
    }
  }

  async collapse() {
    if (this.state === "mini") return;
    this.state = "mini";
    const [w, h] = this.preset().mini;
    try {
      await api.islandResize(w, h);
    } catch {
      /* ignore */
    }
  }

  /** Re-apply the current preset size (after changing island_size or on startup). */
  async applySize() {
    const [w, h] = this.state === "expanded" ? this.preset().exp : this.preset().mini;
    try {
      await api.islandResize(w, h);
    } catch {
      /* ignore */
    }
  }

  toggle() {
    if (this.state === "mini") void this.expand();
    else void this.collapse();
  }
}

export const island = new IslandStore();
