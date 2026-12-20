<script lang="ts">
  import { metrics } from "../../lib/stores/metrics.svelte";
  import { formatBytes, formatRate, percent } from "../../lib/format";
  import Panel from "../shared/Panel.svelte";

  let m = $derived(metrics.latest);
</script>

<Panel title="Live metrics">
  {#if m}
    <div class="grid">
      <div class="cell">
        <div class="kh"><span class="k">CPU</span><span class="v">{m.cpu_percent.toFixed(0)}%</span></div>
        <div class="bar"><i style="width:{Math.min(100, m.cpu_percent)}%"></i></div>
      </div>

      <div class="cell">
        <div class="kh">
          <span class="k">RAM</span>
          <span class="v">{formatBytes(m.mem_used_bytes)} / {formatBytes(m.mem_total_bytes)}</span>
        </div>
        <div class="bar"><i style="width:{percent(m.mem_used_bytes, m.mem_total_bytes)}%"></i></div>
      </div>

      <div class="cell">
        <div class="kh">
          <span class="k">Disk</span>
          <span class="v">{formatBytes(m.disk_avail_bytes)} trống / {formatBytes(m.disk_total_bytes)}</span>
        </div>
        <div class="bar"><i style="width:{percent(m.disk_total_bytes - m.disk_avail_bytes, m.disk_total_bytes)}%"></i></div>
      </div>

      <div class="cell">
        <div class="kh"><span class="k">Network</span></div>
        <div class="v big">↓ {formatRate(m.net_down_bps)} · ↑ {formatRate(m.net_up_bps)}</div>
      </div>

      <div class="cell">
        <div class="kh"><span class="k">Battery</span></div>
        {#if m.battery.has_battery}
          <div class="v big">
            {m.battery.percent ?? "—"}%{#if m.battery.charging} <span class="chg">⚡ sạc</span>{/if}
          </div>
        {:else}
          <div class="v na">Không có pin (máy bàn / không đọc được)</div>
        {/if}
      </div>
    </div>
    <p class="note">
      Giá trị thật từ OS (sysinfo + Windows power API), cập nhật ~1.5s. Mục chưa khả dụng
      hiển thị "—" — NEXORA không bịa số.
    </p>
  {:else}
    <p class="note">Đang chờ mẫu dữ liệu đầu tiên…</p>
  {/if}
</Panel>

<style>
  .grid {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 14px;
  }
  .cell {
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
    padding: 12px 14px;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .kh {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 10px;
  }
  .k {
    font-size: 11px;
    text-transform: uppercase;
    letter-spacing: 1.2px;
    color: var(--nx-text-2);
  }
  .v {
    font-size: 13px;
    font-weight: 600;
    font-variant-numeric: tabular-nums;
  }
  .v.big {
    font-size: 14px;
  }
  .na {
    color: var(--nx-text-2);
    font-weight: 500;
    font-size: 12px;
  }
  .chg {
    color: var(--nx-success);
    font-size: 12px;
  }
  .bar {
    height: 6px;
    border-radius: 999px;
    background: rgba(255, 255, 255, 0.08);
    overflow: hidden;
  }
  .bar i {
    display: block;
    height: 100%;
    background: var(--nx-accent);
    border-radius: 999px;
    transition: width 0.4s ease;
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
</style>
