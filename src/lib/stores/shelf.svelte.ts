import { api } from "../api";
import type { ShelfItem } from "../types";

class ShelfStore {
  items = $state<ShelfItem[]>([]);
  loading = $state(false);
  error = $state("");

  async load() {
    this.loading = true;
    try {
      this.items = await api.shelfList();
    } catch (err) {
      console.error("[NEXORA] shelf load failed", err);
    } finally {
      this.loading = false;
    }
  }

  async add(paths: string[]) {
    this.error = "";
    try {
      const r = await api.shelfAdd(paths);
      if (r.skipped > 0) {
        this.error = `Đã bỏ qua ${r.skipped} mục (không phải tệp hoặc không tồn tại).`;
      }
      await this.load();
    } catch (e) {
      this.error = String(e);
    }
  }

  async remove(id: number) {
    // Removes from the SHELF only — the original file is untouched.
    await api.shelfRemove(id);
    await this.load();
  }

  async clear() {
    await api.shelfClear();
    await this.load();
  }

  async setGroup(id: number, group: string) {
    await api.shelfSetGroup(id, group);
    await this.load();
  }

  async open(id: number) {
    this.error = "";
    try {
      await api.shelfOpen(id);
    } catch (e) {
      this.error = String(e);
    }
  }

  async reveal(id: number) {
    this.error = "";
    try {
      await api.shelfReveal(id);
    } catch (e) {
      this.error = String(e);
    }
  }
}

export const shelf = new ShelfStore();
