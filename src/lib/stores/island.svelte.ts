import { api } from "../api";
import { settings } from "./settings.svelte";
import type { IslandActivity, IslandSize } from "../types";

export type Edge = "top" | "bottom" | "left" | "right";

// Expanded content width per size preset; vertical (left/right) uses a narrower column.
const EXP_W: Record<IslandSize, { h: number; v: number }> = {
  small: { h: 300, v: 190 },
  medium: { h: 360, v: 210 },
  large: { h: 420, v: 236 },
};
// Collapsed pill: horizontal = wide/short, vertical = narrow/tall.
const MINI: Record<"h" | "v", { w: number; height: number }> = {
  h: { w: 150, height: 40 },
  v: { w: 44, height: 104 },
};
// Tucked handle: a small but easy-to-hit bar at the edge (orientation aware).
const TUCK = { h: { w: 64, height: 24 }, v: { w: 24, height: 64 } };

const EXP_MIN = 130;
const EXP_MAX = 560;

class IslandStore {
  state = $state<"mini" | "expanded">("mini");
  tucked = $state(false);
  now = $state<number>(Date.now());
  activity = $state<IslandActivity | null>(null);

  available = $state<string[]>(["clock"]);
  active = $state<string>("clock");
  auto = $state(true);
  dir = $state<1 | -1>(1);
  private overrideUntil = $state(0);

  get edge(): Edge {
    return (settings.settings.island_edge as Edge) || "top";
  }
  get vertical(): boolean {
    return this.edge === "left" || this.edge === "right";
  }
  get expandedWidth(): number {
    const p = EXP_W[settings.settings.island_size] ?? EXP_W.medium;
    return this.vertical ? p.v : p.h;
  }

  setNow(ms: number) {
    this.now = ms;
  }

  async refreshActivity() {
    try {
      this.activity = await api.islandActivity();
    } catch {
      /* keep last */
    }
  }

  async refreshSection() {
    try {
      const s = await api.islandSection();
      if (s.available.length) this.available = s.available;
      if (this.auto && Date.now() >= this.overrideUntil && s.active !== "idle" && this.available.includes(s.active)) {
        this.active = s.active;
      }
      if (!this.available.includes(this.active)) this.active = this.available[0];
    } catch {
      /* ignore */
    }
  }

  select(id: string) {
    const from = this.available.indexOf(this.active);
    const to = this.available.indexOf(id);
    if (to >= 0 && from >= 0) this.dir = to >= from ? 1 : -1;
    this.active = id;
    this.overrideUntil = Date.now() + 30_000;
  }
  goNext() {
    this.dir = 1;
    const i = this.available.indexOf(this.active);
    this.active = this.available[(i + 1) % this.available.length];
    this.overrideUntil = Date.now() + 30_000;
  }
  goPrev() {
    this.dir = -1;
    const i = this.available.indexOf(this.active);
    this.active = this.available[(i - 1 + this.available.length) % this.available.length];
    this.overrideUntil = Date.now() + 30_000;
  }

  /** Wheel / trackpad scroll switches sections (threshold + debounce). */
  private wheelAcc = 0;
  private wheelLock = 0;
  onWheel(delta: number) {
    const now = Date.now();
    if (now < this.wheelLock) return;
    this.wheelAcc += delta;
    if (Math.abs(this.wheelAcc) >= 60) {
      if (this.wheelAcc > 0) this.goNext();
      else this.goPrev();
      this.wheelAcc = 0;
      this.wheelLock = now + 260;
    }
  }

  async expand() {
    if (this.tucked) this.tucked = false;
    if (this.state === "expanded") return;
    this.state = "expanded";
    await this.refreshSection();
    await this.applySize();
  }
  async collapse() {
    if (this.state === "mini") return;
    this.state = "mini";
    await this.applySize();
  }
  async toggle() {
    if (this.tucked) {
      this.tucked = false;
      await this.expand();
    } else if (this.state === "mini") {
      await this.expand();
    } else {
      await this.collapse();
    }
  }
  setTucked(v: boolean) {
    this.tucked = v;
    if (v) this.state = "mini";
    void this.applySize();
  }

  private lastSetH = 0;

  /** Resize the expanded card to its measured content height (throttled to avoid a resize storm). */
  async setSize(contentHeight: number) {
    if (this.tucked || this.state !== "expanded") return;
    const h = Math.max(EXP_MIN, Math.min(EXP_MAX, Math.round(contentHeight) + 12));
    if (Math.abs(h - this.lastSetH) < 8) return; // ignore sub-pixel / async-load jitter
    this.lastSetH = h;
    try {
      await api.islandResize(this.expandedWidth, h, this.edge);
    } catch {
      /* ignore */
    }
  }

  async applySize() {
    let w: number, height: number;
    if (this.tucked) {
      const t = this.vertical ? TUCK.v : TUCK.h;
      w = t.w;
      height = t.height;
    } else if (this.state === "mini") {
      const m = this.vertical ? MINI.v : MINI.h;
      w = m.w;
      height = m.height;
    } else {
      w = this.expandedWidth;
      height = 300;
    }
    this.lastSetH = height;
    try {
      await api.islandResize(w, height, this.edge);
    } catch {
      /* ignore */
    }
  }

  async setEdge(e: Edge) {
    await settings.setIslandEdge(e);
    await this.applySize();
  }

  /** After a manual drag, snap to nearest edge and adopt it. */
  async snapToEdge() {
    try {
      const e = await api.islandSnap();
      if (e) await settings.setIslandEdge(e as Edge);
      await this.applySize();
    } catch {
      /* ignore */
    }
  }
}

export const island = new IslandStore();
