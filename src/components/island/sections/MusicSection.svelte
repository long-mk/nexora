<script lang="ts">
  import { onMount } from "svelte";
  import { music } from "../../../lib/stores/music.svelte";

  onMount(() => music.loadState());
  const st = $derived(music.state);
  const cur = $derived(music.current);
  function fmt(ms: number) {
    const s = Math.max(0, Math.floor(ms / 1000));
    return `${Math.floor(s / 60)}:${(s % 60).toString().padStart(2, "0")}`;
  }
</script>

{#if cur && st}
  <div class="row">
    {#if music.artwork}<img class="art" src={music.artwork} alt="" />
    {:else}<div class="art ph">♪</div>{/if}
    <div class="info">
      <div class="title">{cur.title}</div>
      <div class="artist">{cur.artist}</div>
      <div class="seek">
        <div class="bar"><i style="width:{st.duration_secs ? (st.position_secs / st.duration_secs) * 100 : 0}%"></i></div>
        <span class="tm">{fmt(st.position_secs * 1000)}/{fmt(st.duration_secs * 1000)}</span>
      </div>
    </div>
  </div>
  <div class="ctrl">
    <button onclick={() => music.prev()}>⏮</button>
    <button class="big" onclick={() => music.toggle()}>{st.playing ? "⏸" : "▶"}</button>
    <button onclick={() => music.next()}>⏭</button>
  </div>
{:else}
  <div class="empty"><div class="art ph">♪</div><div class="np">Not Playing</div></div>
{/if}

<style>
  .row { display: flex; gap: 8px; align-items: center; }
  .art { width: 40px; height: 40px; border-radius: 7px; object-fit: cover; background: var(--nx-bg-2); flex-shrink: 0; }
  .ph { display: flex; align-items: center; justify-content: center; color: var(--nx-text-2); font-size: 16px; }
  .info { min-width: 0; flex: 1; }
  .title { font-size: 12px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .artist { font-size: 10px; color: var(--nx-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .seek { display: flex; align-items: center; gap: 6px; margin-top: 4px; }
  .bar { flex: 1; height: 3px; border-radius: 999px; background: rgba(255, 255, 255, 0.12); overflow: hidden; }
  .bar i { display: block; height: 100%; background: var(--nx-accent); }
  .tm { font-size: 9px; color: var(--nx-text-2); font-variant-numeric: tabular-nums; white-space: nowrap; }
  .ctrl { display: flex; justify-content: center; gap: 14px; margin-top: 8px; }
  .ctrl button { background: transparent; border: none; color: var(--nx-text); font-size: 15px; cursor: pointer; }
  .ctrl .big { font-size: 18px; }
  .empty { display: flex; align-items: center; gap: 10px; }
  .np { font-size: 12px; color: var(--nx-text-2); }
</style>
