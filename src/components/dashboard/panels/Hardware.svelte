<script lang="ts">
  import { onMount } from "svelte";
  import { hardware } from "../../../lib/stores/hardware.svelte";
  import { formatBytes } from "../../../lib/format";
  import Panel from "../../shared/Panel.svelte";

  onMount(() => hardware.load());
  const info = $derived(hardware.info);
</script>

<Panel title="Battery">
  {#if info}
    {#if info.battery.has_battery}
      <div class="big">
        {info.battery.percent ?? "—"}% {info.battery.charging ? "· ⚡ đang sạc" : "· 🔋 dùng pin"}
      </div>
    {:else}
      <p class="note">Không có pin (máy bàn / không đọc được).</p>
    {/if}
  {:else}
    <p class="note">{hardware.error ? "Không đọc được." : "Đang tải…"}</p>
  {/if}
</Panel>

<Panel title="Audio devices">
  {#if info && info.audio.length}
    <ul class="list">
      {#each info.audio as d, i (d.name + i)}
        <li class="row">
          <span class="nm">{d.name}</span>
          <span class="tags">
            {#if d.output}<span class="tag out">loa</span>{/if}
            {#if d.input}<span class="tag in">mic</span>{/if}
          </span>
        </li>
      {/each}
    </ul>
  {:else}
    <p class="note">Không tìm thấy thiết bị âm thanh.</p>
  {/if}
</Panel>

<Panel title="Displays">
  {#if info && info.displays.length}
    <ul class="list">
      {#each info.displays as m, i (m.name + i)}
        <li class="row">
          <span class="nm">{m.name}{#if m.primary} <span class="tag out">chính</span>{/if}</span>
          <span class="sub">{m.width}×{m.height} · {m.scale}x</span>
        </li>
      {/each}
    </ul>
  {:else}
    <p class="note">Không đọc được màn hình.</p>
  {/if}
</Panel>

<Panel title="Storage">
  {#if info && info.disks.length}
    <ul class="list">
      {#each info.disks as d (d.mount)}
        <li class="row">
          <span class="nm">{d.mount}</span>
          <span class="sub">{formatBytes(d.available_bytes)} trống / {formatBytes(d.total_bytes)}</span>
        </li>
      {/each}
    </ul>
  {:else}
    <p class="note">Không đọc được ổ đĩa.</p>
  {/if}
</Panel>

<Panel title="Network interfaces">
  {#if info && info.network.length}
    <div class="chips">
      {#each info.network as n (n.name)}
        <span class="tag">{n.name}</span>
      {/each}
    </div>
  {:else}
    <p class="note">Không đọc được card mạng.</p>
  {/if}
</Panel>

<Panel title="USB / Bluetooth / Controllers">
  <p class="note">{info?.usb_bluetooth ?? "Chưa đọc được."}</p>
</Panel>

<div class="bar">
  <button class="primary" onclick={() => hardware.load()} disabled={hardware.loading}>
    {hardware.loading ? "Đang làm mới…" : "Làm mới"}
  </button>
</div>

<style>
  .big {
    font-size: 22px;
    font-weight: 700;
  }
  .note {
    font-size: 12px;
    color: var(--nx-text-2);
    line-height: 1.5;
    margin: 0;
  }
  .list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 8px 10px;
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
  }
  .nm {
    font-size: 13px;
    font-weight: 600;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .sub {
    font-size: 12px;
    color: var(--nx-text-2);
    font-variant-numeric: tabular-nums;
  }
  .tags {
    display: flex;
    gap: 4px;
  }
  .tag {
    font-size: 11px;
    padding: 2px 8px;
    border-radius: 999px;
    background: var(--nx-card);
    color: var(--nx-text-2);
  }
  .tag.out {
    color: var(--nx-success);
  }
  .tag.in {
    color: var(--nx-blue);
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
  }
  .bar {
    margin-top: 4px;
  }
  .primary {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-accent);
    color: #0a0a0c;
    font-weight: 600;
    font-size: 13px;
    border: none;
  }
  .primary:disabled {
    opacity: 0.6;
  }
</style>
