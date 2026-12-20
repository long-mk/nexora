<script lang="ts">
  import { island } from "../../lib/stores/island.svelte";
  import { modules } from "../../lib/stores/modules.svelte";
  import { settings } from "../../lib/stores/settings.svelte";
  import { metrics } from "../../lib/stores/metrics.svelte";
  import { formatBytes } from "../../lib/format";
  import { api } from "../../lib/api";

  let clock = $derived(
    new Date(island.now).toLocaleTimeString([], {
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
    })
  );

  let sysEnabled = $derived(
    modules.modules.some((m) => m.id === "system" && m.enabled)
  );
  let mm = $derived(metrics.latest);
  let activity = $derived(island.activity);
  let active = $derived(!!activity && activity.kind !== "idle");

  function openDashboard() {
    void api.openDashboard();
    void island.collapse();
  }
</script>

<div class="expanded no-drag">
  <header class="row">
    <div class="title">
      <span class="dot"></span>
      <strong>NEXORA</strong>
    </div>
    <button class="icon" title="Collapse" onclick={() => island.collapse()}>⌄</button>
  </header>

  <div class="clock">{clock}</div>

  {#if active}
    <div class="featured" class:alert={activity!.kind === "system-alert"}>
      <span class="fk">{activity!.label}</span>
      {#if activity!.detail}<span class="fd">{activity!.detail}</span>{/if}
      {#if activity!.kind === "now-playing"}
        <div class="npctl">
          <button class="nbtn" title="Trước" onclick={() => api.musicPrev()}>⏮</button>
          <button class="nbtn" title="Tạm dừng" onclick={() => api.musicPause()}>⏸</button>
          <button class="nbtn" title="Tiếp" onclick={() => api.musicNext()}>⏭</button>
        </div>
      {/if}
    </div>
  {/if}

  {#if sysEnabled && mm}
    <section class="metrics">
      <div class="m">
        <span class="mk">CPU</span>
        <span class="mv">{mm.cpu_percent.toFixed(0)}%</span>
      </div>
      <div class="m">
        <span class="mk">RAM</span>
        <span class="mv">{formatBytes(mm.mem_used_bytes)}</span>
      </div>
      {#if mm.battery.has_battery}
        <div class="m">
          <span class="mk">Pin</span>
          <span class="mv">{mm.battery.percent ?? "—"}%{mm.battery.charging ? " ⚡" : ""}</span>
        </div>
      {/if}
    </section>
  {/if}

  <section class="modules">
    <span class="label">Modules</span>
    {#if modules.surfaced.length === 0}
      <p class="empty">No modules enabled yet. Open the Dashboard to enable System, Music, …</p>
    {:else}
      <div class="chips">
        {#each modules.surfaced as m (m.id)}
          <span class="chip" class:planned={m.status === "planned"}>
            {m.name}{#if m.status === "planned"} · soon{/if}
          </span>
        {/each}
      </div>
    {/if}
  </section>

  <footer class="actions">
    <button class="primary" onclick={openDashboard}>Open Dashboard</button>
    <button
      class="ghost"
      onclick={() => settings.toggleTheme()}
      title="Toggle light/dark"
    >
      {settings.settings.theme === "dark" ? "☀ Light" : "☾ Dark"}
    </button>
  </footer>
</div>

<style>
  .expanded {
    width: 100%;
    height: 100%;
    display: flex;
    flex-direction: column;
    gap: 14px;
    padding: 16px 18px;
    background: color-mix(in srgb, var(--nx-island) 88%, transparent);
    border: 1px solid rgba(255, 255, 255, 0.08);
    border-radius: var(--nx-radius-island);
    backdrop-filter: blur(var(--nx-blur));
  }
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
  }
  .title {
    display: flex;
    align-items: center;
    gap: 8px;
    letter-spacing: 1px;
    font-size: 13px;
  }
  .dot {
    width: 9px;
    height: 9px;
    border-radius: 50%;
    background: var(--nx-accent);
    box-shadow: 0 0 10px var(--nx-accent);
  }
  .icon {
    background: transparent;
    border: none;
    color: var(--nx-text-2);
    font-size: 16px;
    padding: 2px 6px;
    border-radius: var(--nx-radius-sm);
  }
  .icon:hover {
    color: var(--nx-text);
    background: var(--nx-card);
  }
  .clock {
    font-size: 40px;
    font-weight: 700;
    font-variant-numeric: tabular-nums;
    letter-spacing: 1px;
  }
  .metrics {
    display: flex;
    gap: 10px;
  }
  .featured {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 10px 12px;
    border-radius: var(--nx-radius-sm);
    background: color-mix(in srgb, var(--nx-accent) 16%, transparent);
    border: 1px solid color-mix(in srgb, var(--nx-accent) 40%, transparent);
  }
  .featured.alert {
    background: color-mix(in srgb, var(--nx-danger) 16%, transparent);
    border-color: color-mix(in srgb, var(--nx-danger) 45%, transparent);
  }
  .featured .fk {
    font-size: 12px;
    text-transform: uppercase;
    letter-spacing: 1px;
    color: var(--nx-text-2);
  }
  .featured .fd {
    font-size: 14px;
    font-weight: 600;
  }
  .npctl {
    margin-left: auto;
    display: flex;
    gap: 4px;
  }
  .nbtn {
    background: rgba(255, 255, 255, 0.08);
    border: none;
    color: var(--nx-text);
    border-radius: 8px;
    width: 30px;
    height: 30px;
    font-size: 13px;
  }
  .nbtn:hover {
    background: rgba(255, 255, 255, 0.18);
  }
  .metrics .m {
    flex: 1;
    display: flex;
    flex-direction: column;
    gap: 2px;
    padding: 8px 10px;
    background: var(--nx-card);
    border-radius: var(--nx-radius-sm);
    border: 1px solid rgba(255, 255, 255, 0.06);
  }
  .metrics .mk {
    font-size: 10px;
    text-transform: uppercase;
    letter-spacing: 1px;
    color: var(--nx-text-2);
  }
  .metrics .mv {
    font-size: 15px;
    font-weight: 700;
    font-variant-numeric: tabular-nums;
  }
  .label {
    font-size: 11px;
    text-transform: uppercase;
    letter-spacing: 1.5px;
    color: var(--nx-text-2);
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    margin-top: 8px;
  }
  .chip {
    font-size: 12px;
    padding: 5px 10px;
    border-radius: 999px;
    background: var(--nx-card);
    border: 1px solid rgba(255, 255, 255, 0.06);
  }
  .chip.planned {
    color: var(--nx-text-2);
    border-style: dashed;
  }
  .empty {
    margin: 8px 0 0;
    font-size: 12px;
    color: var(--nx-text-2);
    line-height: 1.5;
  }
  .actions {
    margin-top: auto;
    display: flex;
    gap: 10px;
  }
  .primary,
  .ghost {
    flex: 1;
    padding: 10px;
    border-radius: var(--nx-radius-sm);
    font-size: 13px;
    font-weight: 600;
    border: 1px solid transparent;
  }
  .primary {
    background: var(--nx-accent);
    color: #0a0a0c;
  }
  .primary:hover {
    filter: brightness(1.08);
  }
  .ghost {
    background: transparent;
    color: var(--nx-text);
    border-color: rgba(255, 255, 255, 0.12);
  }
  .ghost:hover {
    background: var(--nx-card);
  }
</style>
