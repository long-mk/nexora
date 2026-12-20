<script lang="ts">
  import { island } from "../../lib/stores/island.svelte";
  import { modules } from "../../lib/stores/modules.svelte";

  let clock = $derived(
    new Date(island.now).toLocaleTimeString([], {
      hour: "2-digit",
      minute: "2-digit",
    })
  );
  let activity = $derived(island.activity);
  let active = $derived(!!activity && activity.kind !== "idle");
</script>

<button class="mini" onclick={() => island.expand()} aria-label="Open NEXORA Island">
  <span class="dot" class:alert={active && activity!.kind === "system-alert"}></span>
  {#if active}
    <span class="act-label">{activity!.label}</span>
    {#if activity!.detail}
      <span class="act-detail">{activity!.detail}</span>
    {/if}
  {:else}
    <span class="clock">{clock}</span>
  {/if}
  <span class="badge" title="Enabled modules">{modules.enabledCount}</span>
  <span class="chev">⌃</span>
</button>

<style>
  .mini {
    width: 100%;
    height: 52px;
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 0 16px;
    background: var(--nx-island);
    color: var(--nx-text);
    border: 1px solid rgba(255, 255, 255, 0.07);
    border-radius: var(--nx-radius-island);
    backdrop-filter: blur(var(--nx-blur));
    transition: border-color 0.18s ease, transform 0.18s ease;
  }
  .mini:hover {
    border-color: color-mix(in srgb, var(--nx-accent) 65%, transparent);
    transform: scale(1.01);
  }
  .dot {
    width: 9px;
    height: 9px;
    border-radius: 50%;
    background: var(--nx-accent);
    box-shadow: 0 0 10px var(--nx-accent);
  }
  .dot.alert {
    background: var(--nx-danger);
    box-shadow: 0 0 10px var(--nx-danger);
  }
  .act-label {
    font-size: 13px;
    font-weight: 600;
    white-space: nowrap;
  }
  .act-detail {
    font-size: 12px;
    color: var(--nx-text-2);
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    max-width: 150px;
  }
  .clock {
    font-variant-numeric: tabular-nums;
    font-weight: 600;
    letter-spacing: 0.3px;
  }
  .badge {
    margin-left: auto;
    font-size: 12px;
    color: var(--nx-text-2);
    background: var(--nx-card);
    padding: 2px 9px;
    border-radius: 999px;
  }
  .chev {
    color: var(--nx-text-2);
    font-size: 12px;
  }
</style>
