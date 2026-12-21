<script lang="ts">
  import { onMount } from "svelte";
  import { music } from "../../../lib/stores/music.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => {
    music.loadState();
    music.loadExtras();
  });
  const st = $derived(music.state);
  const cur = $derived(music.current);
  const isFav = $derived(cur ? music.favorites.includes(cur.path) : false);

  function fmt(secs: number) {
    const s = Math.max(0, Math.floor(secs));
    return `${Math.floor(s / 60)}:${(s % 60).toString().padStart(2, "0")}`;
  }
  function ratio(e: MouseEvent): number {
    const el = e.currentTarget as HTMLElement;
    const r = el.getBoundingClientRect();
    return r.width ? Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)) : 0;
  }
  function onSeek(e: MouseEvent) {
    if (st?.duration_secs) music.seek(ratio(e) * st.duration_secs);
  }
  function onVol(e: MouseEvent) {
    music.setVolume(Math.round(ratio(e) * 100) / 100);
  }
</script>

{#if cur && st}
  <div class="wrap" class:vertical={island.vertical}>
    <div class="top">
      {#if music.artwork}<img class="art" src={music.artwork} alt="" />
      {:else}<div class="art ph">♪</div>{/if}
      <div class="info">
        <div class="title">{cur.title}</div>
        <div class="artist">{cur.artist}{#if cur.album} · {cur.album}{/if}</div>
      </div>
      <button class="fav" class:on={isFav} onclick={() => cur && music.toggleFavorite(cur.path)} aria-label="Yêu thích">♥</button>
    </div>

    <button class="seek" onclick={onSeek} aria-label="Tua bài">
      <span class="fill" style="width:{st.duration_secs ? (st.position_secs / st.duration_secs) * 100 : 0}%"></span>
    </button>
    <div class="tm"><span>{fmt(st.position_secs)}</span><span>{fmt(st.duration_secs)}</span></div>

    <div class="ctrl">
      <button class="c" class:on={st.repeat} onclick={() => music.setRepeat(!st.repeat)} aria-label="Lặp">⟳</button>
      <button class="c" onclick={() => music.prev()} aria-label="Bài trước">⏮</button>
      <button class="c big" onclick={() => music.toggle()} aria-label="Chạy / Dừng">{st.playing ? "⏸" : "▶"}</button>
      <button class="c" onclick={() => music.next()} aria-label="Bài sau">⏭</button>
      <button class="c" onclick={() => music.stop()} aria-label="Dừng">⏹</button>
    </div>

    <div class="volrow">
      <span class="vlab">Vol</span>
      <button class="vol" onclick={onVol} aria-label="Âm lượng">
        <span class="vfill" style="width:{st.volume * 100}%"></span>
      </button>
      <span class="vpct">{Math.round(st.volume * 100)}</span>
    </div>
  </div>
{:else}
  <div class="empty" class:vertical={island.vertical}>
    <div class="art ph">♪</div>
    <div class="np">Not Playing</div>
  </div>
{/if}

<style>
  .wrap { display: flex; flex-direction: column; }
  .top { display: flex; gap: 8px; align-items: center; }
  .art { width: 40px; height: 40px; border-radius: 7px; object-fit: cover; background: var(--nx-bg-2); flex-shrink: 0; }
  .ph { display: flex; align-items: center; justify-content: center; color: var(--nx-text-2); font-size: 16px; }
  .info { min-width: 0; flex: 1; }
  .title { font-size: 12px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .artist { font-size: 10px; color: var(--nx-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .fav { background: none; border: none; color: var(--nx-text-2); font-size: 14px; cursor: pointer; flex-shrink: 0; padding: 2px; }
  .fav.on { color: var(--nx-accent); }

  .seek { position: relative; height: 4px; margin-top: 8px; border: none; border-radius: 999px; background: rgba(255, 255, 255, 0.14); cursor: pointer; padding: 0; }
  .seek .fill { position: absolute; inset: 0 auto 0 0; border-radius: 999px; background: var(--nx-accent); }
  .tm { display: flex; justify-content: space-between; font-size: 9px; color: var(--nx-text-2); margin-top: 3px; font-variant-numeric: tabular-nums; }

  .ctrl { display: flex; align-items: center; justify-content: space-between; margin-top: 8px; }
  .ctrl .c { background: transparent; border: none; color: var(--nx-text); font-size: 15px; cursor: pointer; padding: 2px 4px; border-radius: 6px; }
  .ctrl .c:hover { background: rgba(255, 255, 255, 0.08); }
  .ctrl .c.on { color: var(--nx-accent); }
  .ctrl .big { font-size: 20px; }

  .volrow { display: flex; align-items: center; gap: 6px; margin-top: 8px; }
  .vlab { font-size: 9px; color: var(--nx-text-2); text-transform: uppercase; letter-spacing: 0.5px; }
  .vol { position: relative; flex: 1; height: 4px; border: none; border-radius: 999px; background: rgba(255, 255, 255, 0.14); cursor: pointer; padding: 0; }
  .vol .vfill { position: absolute; inset: 0 auto 0 0; border-radius: 999px; background: var(--nx-text-2); }
  .vpct { font-size: 9px; color: var(--nx-text-2); font-variant-numeric: tabular-nums; min-width: 18px; text-align: right; }

  .empty { display: flex; align-items: center; gap: 10px; }
  .np { font-size: 12px; color: var(--nx-text-2); }

  /* Vertical (left/right dock): centered, larger artwork, stacked. */
  .wrap.vertical { align-items: stretch; }
  .wrap.vertical .top { flex-direction: column; text-align: center; gap: 6px; }
  .wrap.vertical .art { width: 72px; height: 72px; }
  .wrap.vertical .info { text-align: center; }
  .wrap.vertical .fav { position: absolute; top: 0; right: 0; }
  .wrap.vertical .top { position: relative; }
  .wrap.vertical .ctrl { justify-content: center; gap: 10px; }
  .empty.vertical { flex-direction: column; gap: 6px; padding: 8px 0; }
</style>
