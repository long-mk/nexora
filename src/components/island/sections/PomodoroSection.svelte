<script lang="ts">
  import { onMount } from "svelte";
  import { productivity as prod } from "../../../lib/stores/productivity.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => prod.loadState());
  const p = $derived(prod.state?.pomodoro);

  function fmt(ms: number) {
    const s = Math.max(0, Math.floor(ms / 1000));
    return `${Math.floor(s / 60)}:${(s % 60).toString().padStart(2, "0")}`;
  }
  // Real totals from backend fields (completed × work_secs) — no fabrication.
  const totalFocusSecs = $derived(p ? p.completed * p.work_secs : 0);
  const doneInCycle = $derived(p ? p.completed % 4 : 0);
  const longDue = $derived(p ? p.completed > 0 && p.completed % 4 === 0 : false);
  function fmtDur(secs: number) {
    const h = Math.floor(secs / 3600);
    const m = Math.round((secs % 3600) / 60);
    return h ? `${h}h${m.toString().padStart(2, "0")}` : `${m}m`;
  }
</script>

{#if p}
  <div class="wrap" class:vertical={island.vertical}>
    <div class="head">
      <span class="phase">{p.phase === "work" ? "Focus" : "Break"}</span>
      <span class="cfg">{Math.round(p.work_secs / 60)}/{Math.round(p.break_secs / 60)}</span>
    </div>

    <div class="big">{fmt(p.remaining_ms)}</div>

    <div class="cycle">
      {#each [1, 2, 3, 4] as n (n)}
        <span class="seg" class:done={n <= doneInCycle}>{n}</span>
      {/each}
      <span class="seg long" class:done={longDue}>Long</span>
    </div>

    <div class="meta">{fmtDur(totalFocusSecs)} · {p.completed} phiên</div>

    <div class="ctrl">
      {#if p.running}
        <button class="primary" onclick={() => prod.pomoPause()}>Pause</button>
      {:else}
        <button class="primary" onclick={() => prod.pomoStart()}>{p.completed > 0 ? "Resume" : "Start"}</button>
      {/if}
      <button class="ghost" onclick={() => prod.pomoReset()}>Reset</button>
    </div>
  </div>
{/if}

<style>
  .wrap { display: flex; flex-direction: column; }
  .head { display: flex; justify-content: space-between; align-items: baseline; }
  .phase { font-size: 11px; text-transform: uppercase; letter-spacing: 1px; color: var(--nx-accent); font-weight: 700; }
  .cfg { font-size: 10px; color: var(--nx-text-2); font-variant-numeric: tabular-nums; }
  .big { font-size: 30px; font-weight: 700; font-variant-numeric: tabular-nums; text-align: center; margin: 2px 0; }

  .cycle { display: flex; gap: 5px; justify-content: center; align-items: center; margin: 4px 0; }
  .seg { min-width: 20px; height: 20px; padding: 0 4px; border-radius: 6px; display: flex; align-items: center; justify-content: center; font-size: 10px; font-weight: 700; color: var(--nx-text-2); background: rgba(255, 255, 255, 0.08); border: 1px solid rgba(255, 255, 255, 0.1); }
  .seg.done { background: color-mix(in srgb, var(--nx-accent) 28%, transparent); color: var(--nx-text); border-color: var(--nx-accent); }
  .seg.long { font-size: 9px; }
  .seg.long.done { background: var(--nx-accent); color: #0a0a0c; }

  .meta { text-align: center; font-size: 10px; color: var(--nx-text-2); margin-bottom: 6px; font-variant-numeric: tabular-nums; }
  .ctrl { display: flex; gap: 8px; justify-content: center; }
  button { padding: 6px 14px; border-radius: var(--nx-radius-sm); font-size: 12px; font-weight: 600; border: 1px solid transparent; cursor: pointer; }
  .primary { background: var(--nx-accent); color: #0a0a0c; }
  .ghost { background: transparent; color: var(--nx-text); border-color: rgba(255, 255, 255, 0.14); }

  .wrap.vertical .big { font-size: 26px; }
  .wrap.vertical .cycle { flex-wrap: wrap; }
</style>
