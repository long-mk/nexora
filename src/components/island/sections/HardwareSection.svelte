<script lang="ts">
  import { onMount } from "svelte";
  import { hardware } from "../../../lib/stores/hardware.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => { if (!hardware.info) hardware.load(); });
  const info = $derived(hardware.info);
</script>

{#if info}
  <div class="grid" class:vertical={island.vertical}>
    <div class="cell"><span class="k">Battery</span><span class="v">{info.battery.has_battery ? (info.battery.percent ?? "—") + "%" + (info.battery.charging ? " ⚡" : "") : "—"}</span></div>
    <div class="cell"><span class="k">Displays</span><span class="v">{info.displays.length}</span></div>
    <div class="cell"><span class="k">Audio</span><span class="v">{info.audio.length}</span></div>
    <div class="cell"><span class="k">Disks</span><span class="v">{info.disks.length}</span></div>
  </div>
  {#if info.audio.length}<div class="dev">{info.audio[0].name}</div>{/if}
{:else}
  <div class="empty">{hardware.error ? "Không đọc được." : "Đang tải…"}</div>
{/if}

<style>
  .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; }
  .grid.vertical { grid-template-columns: 1fr; }
  .cell { background: var(--nx-bg-2); border-radius: var(--nx-radius-sm); padding: 7px 8px; display: flex; justify-content: space-between; align-items: baseline; }
  .k { font-size: 10px; color: var(--nx-text-2); text-transform: uppercase; letter-spacing: .4px; }
  .v { font-size: 13px; font-weight: 700; }
  .dev { margin-top: 8px; font-size: 11px; color: var(--nx-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .empty { font-size: 11px; color: var(--nx-text-2); text-align: center; padding: 8px 0; }
</style>
