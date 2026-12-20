import { api } from "../api";
import type { ScreenshotItem } from "../types";

class ScreenToolsStore {
  items = $state<ScreenshotItem[]>([]);
  previews = $state<Record<number, string>>({});
  languages = $state<string[]>([]);
  busy = $state(false);
  error = $state("");

  async load() {
    try {
      this.items = await api.stList();
      for (const it of this.items) {
        if (!(it.id in this.previews)) {
          const url = await api.stImage(it.id);
          if (url) this.previews = { ...this.previews, [it.id]: url };
        }
      }
    } catch (e) {
      this.error = String(e);
    }
  }

  async loadLanguages() {
    this.languages = await api.stLanguages();
  }

  async capture() {
    this.busy = true;
    this.error = "";
    try {
      await api.stCapture();
      await this.load();
    } catch (e) {
      this.error = String(e);
    } finally {
      this.busy = false;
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

  async ocr(id: number, lang: string) {
    this.error = "";
    this.busy = true;
    try {
      await api.stOcr(id, lang);
      await this.load();
    } catch (e) {
      this.error = "OCR thất bại: " + String(e);
    } finally {
      this.busy = false;
    }
  }

  async remove(id: number) {
    await api.stDelete(id);
    delete this.previews[id];
    await this.load();
  }

  async clear() {
    await api.stClear();
    this.previews = {};
    await this.load();
  }
}

export const screentools = new ScreenToolsStore();
