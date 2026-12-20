import { api } from "../api";
import type { ModuleInfo } from "../types";

class ModulesStore {
  modules = $state<ModuleInfo[]>([]);
  ready = $state(false);

  async load() {
    try {
      this.modules = await api.listModules();
    } catch (err) {
      console.error("[NEXORA] modules load failed", err);
    } finally {
      this.ready = true;
    }
  }

  async toggle(id: string, enabled: boolean) {
    try {
      this.modules = await api.setModuleEnabled(id, enabled);
    } catch (err) {
      console.error("[NEXORA] toggle failed", err);
    }
  }

  /** Modules the user can actually surface on the Island (Core/Settings are chrome). */
  get surfaced(): ModuleInfo[] {
    return this.modules.filter(
      (m) => m.enabled && m.id !== "core" && m.id !== "settings"
    );
  }

  get enabledCount(): number {
    return this.surfaced.length;
  }
}

export const modules = new ModulesStore();
