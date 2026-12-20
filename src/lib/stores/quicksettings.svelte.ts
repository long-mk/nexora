import { api } from "../api";
import type { AudioDevices, VolumeInfo } from "../types";

class QuickSettingsStore {
  volume = $state<VolumeInfo>({ available: false, level: 0, muted: false, error: null });
  devices = $state<AudioDevices | null>(null);
  busy = $state(false);
  notice = $state("");
  error = $state("");

  async load() {
    this.volume = await api.qsGetVolume();
    try {
      this.devices = await api.qsGetDevices();
    } catch {
      this.devices = null;
    }
  }

  /** Commit a volume level; the OS reads it back so `volume` reflects the true value. */
  async setVolume(level: number) {
    this.busy = true;
    this.error = "";
    try {
      this.volume = await api.qsSetVolume(Math.round(level));
      this.notice = `Âm lượng: ${this.volume.level}% (đã xác nhận từ OS)`;
    } catch (e) {
      this.error = "Không đặt được âm lượng: " + String(e);
      await this.refreshVolume();
    } finally {
      this.busy = false;
    }
  }

  async toggleMute() {
    this.busy = true;
    this.error = "";
    try {
      this.volume = await api.qsSetMute(!this.volume.muted);
      this.notice = this.volume.muted ? "Đã tắt tiếng (OS xác nhận)" : "Đã bật tiếng (OS xác nhận)";
    } catch (e) {
      this.error = "Lỗi mute: " + String(e);
      await this.refreshVolume();
    } finally {
      this.busy = false;
    }
  }

  private async refreshVolume() {
    this.volume = await api.qsGetVolume();
  }

  async openSettings(page: string) {
    this.error = "";
    try {
      await api.openSettingsPage(page);
      this.notice = `Đã mở trang Cài đặt (${page}) trong Windows.`;
    } catch (e) {
      this.error = "Không mở được Settings: " + String(e);
    }
  }
}

export const quickSettings = new QuickSettingsStore();
