import { api } from "../api";
import type { ScreenshotItem } from "../types";

class ScreenToolsStore {
  items = $state<ScreenshotItem[]>([]); // files in the OS Screenshots folder
  previews = $state<Record<string, string>>({}); // keyed by path
  dir = $state("");
  retentionDays = $state(0);
  busy = $state(false);
  error = $state("");
  private loading = false;

  private async ensureThumbs(paths: string[]) {
    const missing = paths.filter((p) => !(p in this.previews));
    if (missing.length === 0) return;
    const res = await Promise.all(
      missing.map(async (p) => [p, await api.stThumb(p, 420)] as const)
    );
    const patch: Record<string, string> = {};
    for (const [p, url] of res) if (url) patch[p] = url;
    if (Object.keys(patch).length) this.previews = { ...this.previews, ...patch };
  }

  async load() {
    if (this.loading) return; // guard overlapping reloads
    this.loading = true;
    try {
      this.items = await api.stList();
      await this.ensureThumbs(this.items.map((i) => i.path));
    } catch (e) {
      this.error = String(e);
    } finally {
      this.loading = false;
    }
  }

  async loadDir() {
    try {
      this.dir = await api.stScreenshotsDir();
    } catch {
      /* ignore */
    }
  }

  async loadRetention() {
    try {
      this.retentionDays = await api.stGetRetentionDays();
    } catch {
      /* keep default */
    }
  }

  async setRetention(days: number) {
    this.retentionDays = days;
    try {
      await api.stSetRetentionDays(days);
      await this.load(); // retention may have recycled files
    } catch (e) {
      this.error = String(e);
    }
  }

  // Move a screenshot to the Windows Recycle Bin (recoverable there).
  async trash(path: string) {
    this.error = "";
    try {
      await api.stTrash(path);
      delete this.previews[path];
      this.items = this.items.filter((x) => x.path !== path);
    } catch (e) {
      this.error = String(e);
    }
  }

  async import(path: string) {
    this.error = "";
    try {
      await api.stImport(path);
      await this.load();
    } catch (e) {
      this.error = String(e);
    }
  }
}

export const screentools = new ScreenToolsStore();
