<script lang="ts">
  import { onMount } from "svelte";
  import { metrics } from "../../../lib/stores/metrics.svelte";
  import { quickSettings as qs } from "../../../lib/stores/quicksettings.svelte";
  import { island } from "../../../lib/stores/island.svelte";
  import { formatBytes } from "../../../lib/format";

  onMount(async () => {
    if (!metrics.latest) await metrics.init();
    if (!qs.volume.available) await qs.load();
  });
  const m = $derived(metrics.latest);
  const vol = $derived(qs.volume);
</script>

{#if m}
  <div class="grid" class:vertical={island.vertical}>
    <div class="cell"><span class="k">CPU</span><span class="v">{m.cpu_percent.toFixed(0)}%</span></div>
    <div class="cell"><span class="k">RAM</span><span class="v">{formatBytes(m.mem_used_bytes)}</span></div>
    <div class="cell"><span class="k">Disk</span><span class="v">{formatBytes(m.disk_avail_bytes)}</span></div>
    <div class="cell"><span class="k">Pin</span><span class="v">{m.battery.has_battery ? (m.battery.percent ?? "—") + "%" : "—"}</span></div>
  </div>
{/if}

<div class="vol">
  <button class="mute" onclick={() => qs.toggleMute()}>{vol.muted ? "🔇" : "🔊"}</button>
  <input
    type="range" min="0" max="100" value={vol.level} disabled={!vol.available}
    onchange={(e) => qs.setVolume(Number((e.target as HTMLInputElement).value))}
  />
  <span class="pct">{vol.available ? vol.level + "%" : "n/a"}</span>
</div>

<style>
  .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; margin-bottom: 8px; }
  .grid.vertical { grid-template-columns: 1fr; }
  .cell { background: var(--nx-bg-2); border-radius: var(--nx-radius-sm); padding: 6px 8px; display: flex; justify-content: space-between; }
  .k { font-size: 10px; color: var(--nx-text-2); text-transform: uppercase; letter-spacing: .4px; }
  .v { font-size: 12px; font-weight: 600; font-variant-numeric: tabular-nums; }
  .vol { display: flex; align-items: center; gap: 8px; }
  .mute { background: var(--nx-bg-2); border: 1px solid rgba(255,255,255,0.08); border-radius: 7px; width: 28px; height: 28px; cursor: pointer; font-size: 13px; }
  .vol input { flex: 1; accent-color: var(--nx-accent); height: 4px; }
  .pct { font-size: 11px; font-variant-numeric: tabular-nums; min-width: 34px; text-align: right; }
</style>
