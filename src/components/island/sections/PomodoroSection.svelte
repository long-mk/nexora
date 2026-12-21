<script lang="ts">
  import { onMount } from "svelte";
  import { productivity as prod } from "../../../lib/stores/productivity.svelte";

  onMount(() => prod.loadState());
  const p = $derived(prod.state?.pomodoro);
  function fmt(ms: number) {
    const s = Math.max(0, Math.floor(ms / 1000));
    return `${Math.floor(s / 60)}:${(s % 60).toString().padStart(2, "0")}`;
  }
</script>

{#if p}
  <div class="head">
    <span class="phase">{p.phase === "work" ? "Focus" : "Break"}</span>
    <span class="meta">{p.completed} hiệp</span>
  </div>
  <div class="big">{fmt(p.remaining_ms)}</div>
  <div class="dots">
    {#each [0, 1, 2, 3] as i}<span class="dot" class:on={p.completed % 4 > i && p.completed > 0}></span>{/each}
  </div>
  <div class="ctrl">
    {#if p.running}
      <button class="primary" onclick={() => prod.pomoPause()}>Pause</button>
    {:else}
      <button class="primary" onclick={() => prod.pomoStart()}>Start</button>
    {/if}
    <button class="ghost" onclick={() => prod.pomoReset()}>Reset</button>
  </div>
{/if}

<style>
  .head { display: flex; justify-content: space-between; align-items: baseline; }
  .phase { font-size: 11px; text-transform: uppercase; letter-spacing: 1px; color: var(--nx-accent); font-weight: 700; }
  .meta { font-size: 10px; color: var(--nx-text-2); }
  .big { font-size: 30px; font-weight: 700; font-variant-numeric: tabular-nums; text-align: center; margin: 2px 0; }
  .dots { display: flex; gap: 5px; justify-content: center; margin-bottom: 8px; }
  .dot { width: 6px; height: 6px; border-radius: 50%; background: rgba(255, 255, 255, 0.2); }
  .dot.on { background: var(--nx-accent); }
  .ctrl { display: flex; gap: 8px; justify-content: center; }
  button { padding: 6px 14px; border-radius: var(--nx-radius-sm); font-size: 12px; font-weight: 600; border: 1px solid transparent; cursor: pointer; }
  .primary { background: var(--nx-accent); color: #0a0a0c; }
  .ghost { background: transparent; color: var(--nx-text); border-color: rgba(255, 255, 255, 0.14); }
</style>
