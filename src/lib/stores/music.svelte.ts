import { api } from "../api";
import type { HistoryEntry, MusicState, Track } from "../types";

class MusicStore {
  state = $state<MusicState | null>(null);
  library = $state<Track[]>([]);
  favorites = $state<string[]>([]);
  history = $state<HistoryEntry[]>([]);
  artwork = $state<string | null>(null);
  loading = $state(false);
  error = $state("");

  get current(): Track | null {
    const s = this.state;
    if (!s || s.current == null) return null;
    return s.queue[s.current] ?? null;
  }

  async loadState() {
    try {
      this.state = await api.musicState();
      const cur = this.current;
      if (cur) {
        this.artwork = await api.musicArtwork(cur.path);
      }
    } catch (e) {
      this.error = String(e);
    }
  }

  async refresh() {
    await this.loadState();
  }

  async scan(dir: string) {
    this.loading = true;
    this.error = "";
    try {
      this.library = await api.musicScan(dir);
      if (this.library.length === 0) this.error = "Không tìm thấy tệp âm thanh trong thư mục.";
    } catch (e) {
      this.error = String(e);
    } finally {
      this.loading = false;
    }
  }

  async playFromLibrary(index: number) {
    this.error = "";
    const tracks = this.library;
    try {
      await api.musicPlayQueue(tracks, index);
      await this.loadState();
    } catch (e) {
      this.error = String(e);
    }
  }

  async playQueue(tracks: Track[], start = 0) {
    await api.musicPlayQueue(tracks, start);
    await this.loadState();
  }

  async toggle() {
    await api.musicToggle();
    await this.loadState();
  }
  async next() {
    await api.musicNext();
    await this.loadState();
  }
  async prev() {
    await api.musicPrev();
    await this.loadState();
  }
  async stop() {
    await api.musicStop();
    await this.loadState();
  }
  async seek(secs: number) {
    await api.musicSeek(secs);
    await this.loadState();
  }
  async setVolume(v: number) {
    await api.musicSetVolume(v);
    await this.loadState();
  }
  async setRepeat(r: boolean) {
    await api.musicSetRepeat(r);
    await this.loadState();
  }
  async loadExtras() {
    try {
      this.favorites = await api.musicFavorites();
      this.history = await api.musicHistory(20);
    } catch {
      /* ignore */
    }
  }
  async toggleFavorite(path: string) {
    const fav = !this.favorites.includes(path);
    await api.musicFavoriteToggle(path, fav);
    await this.loadExtras();
  }
}

export const music = new MusicStore();
