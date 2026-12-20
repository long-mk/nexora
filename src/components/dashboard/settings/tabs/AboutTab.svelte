<script lang="ts">
  import { onMount } from "svelte";
  import { api } from "../../../../lib/api";
  import type { SystemInfo } from "../../../../lib/types";
  import Panel from "../../../shared/Panel.svelte";

  let info = $state<SystemInfo | null>(null);

  onMount(async () => {
    try {
      info = await api.systemInfo();
    } catch {
      info = null;
    }
  });
</script>

<Panel title="About">
  <dl class="kv">
    <div><dt>Product</dt><dd>NEXORA</dd></div>
    <div><dt>Version</dt><dd>v{info?.app_version ?? "—"}</dd></div>
    <div><dt>Stack</dt><dd>Tauri v2 · Rust · Svelte 5 · SQLite</dd></div>
    <div><dt>Platform</dt><dd>{info ? `${info.os} · ${info.arch}` : "—"}</dd></div>
    <div><dt>Stage</dt><dd>Phase 1 — Core + Dynamic Island</dd></div>
  </dl>
  <p class="note">
    Local-first, open-source-first. Not sao chép mã nguồn của repo tham khảo GPL
    (xem <code>docs/OPEN_SOURCE_AUDIT.md</code>).
  </p>
</Panel>

<Panel title="Diagnostics">
  <dl class="kv">
    <div><dt>Local time</dt><dd>{info ? new Date(info.now_unix_ms).toLocaleString() : "—"}</dd></div>
    <div>
      <dt>Live metrics</dt>
      <dd class={info?.metrics_available ? "ok" : "warn"}>
        {info?.metrics_available ? "Available" : "Chưa có (Phase 2)"}
      </dd>
    </div>
  </dl>
</Panel>

<style>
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
    gap: 16px;
  }
  dt {
    color: var(--nx-text-2);
    font-size: 13px;
  }
  dd {
    margin: 0;
    font-weight: 600;
    font-size: 14px;
    text-align: right;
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
  code {
    background: var(--nx-bg-2);
    padding: 1px 6px;
    border-radius: 6px;
    font-size: 12px;
  }
</style>
