import { api } from "../api";
import type { SystemMetrics } from "../types";

class MetricsStore {
  latest = $state<SystemMetrics | null>(null);
  ready = $state(false);

  /** Initial fetch of the cached snapshot (may be null before the first sample). */
  async init() {
    try {
      this.latest = await api.getSystemMetrics();
    } catch (err) {
      console.error("[NEXORA] metrics init failed", err);
    } finally {
      this.ready = true;
    }
  }

  /** Called by the App when a system://metrics-updated event arrives. */
  set(m: SystemMetrics) {
    this.latest = m;
  }

  get hasData(): boolean {
    return this.latest != null;
  }
}

export const metrics = new MetricsStore();
