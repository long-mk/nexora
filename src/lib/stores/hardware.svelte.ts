import { api } from "../api";
import type { HardwareInfo } from "../types";

class HardwareStore {
  info = $state<HardwareInfo | null>(null);
  loading = $state(false);
  error = $state("");

  async load() {
    this.loading = true;
    this.error = "";
    try {
      this.info = await api.hardwareSummary();
    } catch (e) {
      this.error = String(e);
    } finally {
      this.loading = false;
    }
  }
}

export const hardware = new HardwareStore();
