import { api } from "../api";
import type { ClipboardImageData, ClipboardItem } from "../types";

class ClipboardStore {
  items = $state<ClipboardItem[]>([]);
  query = $state("");
  paused = $state(false);
  loading = $state(false);
  private imageCache = new Map<number, ClipboardImageData>();

  async load() {
    this.loading = true;
    try {
      this.items = await api.clipboardList(this.query || undefined, 100);
      this.paused = await api.clipboardGetPaused();
    } catch (err) {
      console.error("[NEXORA] clipboard load failed", err);
    } finally {
      this.loading = false;
    }
  }

  async refresh() {
    this.items = await api.clipboardList(this.query || undefined, 100);
  }

  async search(q: string) {
    this.query = q;
    await this.refresh();
  }

  async pin(id: number, pinned: boolean) {
    await api.clipboardPin(id, pinned);
    await this.refresh();
  }

  async remove(id: number) {
    await api.clipboardDelete(id);
    this.imageCache.delete(id);
    await this.refresh();
  }

  async copy(id: number) {
    await api.clipboardCopy(id);
  }

  async clear(keepPinned: boolean) {
    await api.clipboardClear(keepPinned);
    this.imageCache.clear();
    await this.refresh();
  }

  async setPaused(p: boolean) {
    this.paused = p;
    await api.clipboardSetPaused(p);
  }

  async imageData(id: number): Promise<ClipboardImageData | null> {
    const hit = this.imageCache.get(id);
    if (hit) return hit;
    const d = await api.clipboardImageData(id);
    if (d) this.imageCache.set(id, d);
    return d;
  }
}

export const clipboard = new ClipboardStore();
