<script lang="ts">
  import { onMount } from "svelte";
  import { api } from "../../lib/api";
  import type { SystemInfo } from "../../lib/types";
  import Panel from "../shared/Panel.svelte";
  import ModuleList from "./ModuleList.svelte";
  import MetricsPanel from "./MetricsPanel.svelte";

  let info = $state<SystemInfo | null>(null);
  let error = $state("");

  onMount(async () => {
    try {
      info = await api.systemInfo();
    } catch (err) {
      error = String(err);
    }
  });
</script>

<div class="ov">
<MetricsPanel />

<div class="grid">
  <Panel title="System">
    {#if info}
      <dl class="kv">
        <div><dt>Platform</dt><dd>{info.os} · {info.arch}</dd></div>
        <div><dt>NEXORA</dt><dd>v{info.app_version}</dd></div>
        <div>
          <dt>Local time</dt>
          <dd>{new Date(info.now_unix_ms).toLocaleString()}</dd>
        </div>
        <div>
          <dt>Live metrics</dt>
          <dd class={info.metrics_available ? "ok" : "warn"}>
            {info.metrics_available ? "Available" : "Phase 2 — not yet wired"}
          </dd>
        </div>
      </dl>
    {:else}
      <p class="muted">{error ? "Could not read system info." : "Loading…"}</p>
    {/if}
    <p class="note">
      Thông tin định danh thật từ OS. Chỉ số CPU/RAM/Disk/Network/Battery ở panel
      <strong>Live metrics</strong> phía trên — số thật, mục chưa khả dụng hiện "—".
    </p>
  </Panel>

  <Panel title="Modules">
    <ModuleList />
    <p class="note">
      Core and Settings are always on. Other modules surface on the Island once enabled.
      "planned" modules are honest placeholders until their phase ships.
    </p>
  </Panel>
</div>
</div>

<style>
  .ov {
    display: flex;
    flex-direction: column;
    gap: var(--nx-gap);
  }
  .grid {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: var(--nx-gap);
    align-items: start;
  }
  .kv {
    display: flex;
    flex-direction: column;
    gap: 10px;
    margin: 0;
  }
  .kv > div {
    display: flex;
    justify-content: space-between;
    align-items: baseline;
  }
  dt {
    color: var(--nx-text-2);
    font-size: 13px;
  }
  dd {
    margin: 0;
    font-weight: 600;
    font-size: 14px;
  }
  .ok {
    color: var(--nx-success);
  }
  .warn {
    color: var(--nx-warning);
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
  .muted {
    color: var(--nx-text-2);
    font-size: 13px;
  }
</style>
