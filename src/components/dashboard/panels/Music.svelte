<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { open } from "@tauri-apps/plugin-dialog";
  import { music } from "../../../lib/stores/music.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import Panel from "../../shared/Panel.svelte";

  let unlisten: (() => void) | undefined;
  let timer: ReturnType<typeof setInterval> | undefined;

  function fmt(secs: number): string {
    if (!isFinite(secs) || secs < 0) return "0:00";
    const m = Math.floor(secs / 60);
    const s = Math.floor(secs % 60);
    return `${m}:${s.toString().padStart(2, "0")}`;
  }

  const st = $derived(music.state);
  const cur = $derived(music.current);

  async function pickFolder() {
    const dir = await open({ directory: true, multiple: false });
    if (typeof dir === "string") await music.scan(dir);
  }

  onMount(async () => {
    await music.loadState();
    await music.loadExtras();
    timer = setInterval(() => {
      if (music.state?.playing) void music.loadState();
    }, 1000);
    try {
      unlisten = await listen(EVENTS.musicState, () => music.loadState());
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => {
    clearInterval(timer);
    unlisten?.();
  });
</script>

<Panel title="Now playing">
  {#if st && !st.output_available}
    <p class="warn">Không mở được thiết bị âm thanh — phát nhạc khả dụng trên máy này? NEXORA không giả phát.</p>
  {/if}

  {#if cur && st}
    <div class="np">
      <div class="cover">
        {#if music.artwork}
          <img src={music.artwork} alt="artwork" />
        {:else}
          <span class="noart">♪</span>
        {/if}
      </div>
      <div class="meta">
        <div class="title">{cur.title}</div>
        <div class="artist">{cur.artist}</div>
        {#if cur.album}<div class="album">{cur.album}</div>{/if}

        <div class="seek">
          <span class="t">{fmt(st.position_secs)}</span>
          <input
            type="range"
            min="0"
            max={Math.max(1, st.duration_secs)}
            step="1"
            value={Math.floor(st.position_secs)}
            onchange={(e) => music.seek(Number((e.target as HTMLInputElement).value))}
          />
          <span class="t">{fmt(st.duration_secs)}</span>
        </div>

        <div class="transport">
          <button class="tbtn" onclick={() => music.prev()} title="Trước">⏮</button>
          <button class="tbtn big" onclick={() => music.toggle()} title="Chơi/Tạm dừng">
            {st.playing ? "⏸" : "▶"}
          </button>
          <button class="tbtn" onclick={() => music.next()} title="Tiếp">⏭</button>
          <button class="tbtn" onclick={() => music.stop()} title="Dừng">⏹</button>

          <div class="vol">
            <span>🔊</span>
            <input
              type="range"
              min="0"
              max="1"
              step="0.01"
              value={st.volume}
              onchange={(e) => music.setVolume(Number((e.target as HTMLInputElement).value))}
            />
          </div>

          <label class="rep">
            <input type="checkbox" checked={st.repeat} onchange={(e) => music.setRepeat((e.target as HTMLInputElement).checked)} />
            Lặp
          </label>
          <button
            class="fav"
            class:on={music.favorites.includes(cur.path)}
            onclick={() => music.toggleFavorite(cur.path)}
            title="Ưa thích"
          >
            {music.favorites.includes(cur.path) ? "★" : "☆"}
          </button>
        </div>
      </div>
    </div>
  {:else}
    <p class="note">Chưa phát gì. Chọn thư mục nhạc và bấm một bài.</p>
  {/if}

  {#if st && !st.smtc_available}
    <p class="note">Windows media session (SMTC) chưa khả dụng trên máy này.</p>
  {/if}
</Panel>

<Panel title="Library">
  <div class="libbar">
    <button class="primary" onclick={pickFolder}>Chọn thư mục nhạc…</button>
    {#if music.library.length}
      <span class="count">{music.library.length} bài</span>
    {/if}
  </div>
  {#if music.loading}<p class="note">Đang quét…</p>
  {:else if music.error && music.library.length === 0}<p class="note">{music.error}</p>
  {:else if music.library.length === 0}<p class="note">Chưa có thư mục.</p>
  {:else}
    <ul class="list">
      {#each music.library as t, i (t.path)}
        <li class="row" class:playing={cur?.path === t.path}>
          <button class="playbtn" onclick={() => music.playFromLibrary(i)}>{cur?.path === t.path && st?.playing ? "⏸" : "▶"}</button>
          <div class="info">
            <span class="nm">{t.title}</span>
            <span class="sub">{t.artist}{#if t.duration_secs} · {fmt(t.duration_secs)}{/if}</span>
          </div>
        </li>
      {/each}
    </ul>
  {/if}
</Panel>

<div class="two">
  <Panel title="Favorites">
    {#if music.favorites.length === 0}
      <p class="note">Chưa có bài ưa thích.</p>
    {:else}
      <ul class="list">
        {#each music.favorites as p (p)}
          <li class="row"><span class="nm">{p.split(/[\\/]/).pop()}</span></li>
        {/each}
      </ul>
    {/if}
  </Panel>

  <Panel title="History">
    {#if music.history.length === 0}
      <p class="note">Chưa có lịch sử phát.</p>
    {:else}
      <ul class="list">
        {#each music.history as h (h.played_at + h.path)}
          <li class="row">
            <div class="info">
              <span class="nm">{h.title}</span>
              <span class="sub">{h.artist} · {new Date(h.played_at).toLocaleTimeString()}</span>
            </div>
          </li>
        {/each}
      </ul>
    {/if}
  </Panel>
</div>

<style>
  .warn {
    color: var(--nx-warning);
    font-size: 13px;
    margin: 0 0 12px;
  }
  .np {
    display: flex;
    gap: 16px;
  }
  .cover {
    width: 120px;
    height: 120px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
    overflow: hidden;
    display: flex;
    align-items: center;
    justify-content: center;
    flex-shrink: 0;
  }
  .cover img {
    width: 100%;
    height: 100%;
    object-fit: cover;
  }
  .noart {
    font-size: 40px;
    color: var(--nx-text-2);
  }
  .meta {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 4px;
  }
  .title {
    font-size: 16px;
    font-weight: 700;
  }
  .artist {
    font-size: 13px;
    color: var(--nx-text-2);
  }
  .album {
    font-size: 12px;
    color: var(--nx-text-2);
  }
  .seek {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-top: 8px;
  }
  .seek .t {
    font-size: 11px;
    color: var(--nx-text-2);
    font-variant-numeric: tabular-nums;
    min-width: 34px;
  }
  .seek input {
    flex: 1;
    accent-color: var(--nx-accent);
  }
  .transport {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-top: 10px;
    flex-wrap: wrap;
  }
  .tbtn {
    background: var(--nx-bg-2);
    border: 1px solid rgba(255, 255, 255, 0.08);
    border-radius: var(--nx-radius-sm);
    width: 38px;
    height: 38px;
    font-size: 16px;
  }
  .tbtn.big {
    background: var(--nx-accent);
    color: #0a0a0c;
    border-color: transparent;
    font-size: 18px;
  }
  .vol {
    display: flex;
    align-items: center;
    gap: 6px;
    min-width: 140px;
  }
  .vol input {
    width: 90px;
    accent-color: var(--nx-accent);
  }
  .rep {
    font-size: 12px;
    color: var(--nx-text-2);
    display: flex;
    align-items: center;
    gap: 4px;
  }
  .fav {
    background: transparent;
    border: none;
    font-size: 18px;
    color: var(--nx-text-2);
  }
  .fav.on {
    color: var(--nx-warning);
  }
  .libbar {
    display: flex;
    align-items: center;
    gap: 12px;
    margin-bottom: 12px;
  }
  .count {
    font-size: 12px;
    color: var(--nx-text-2);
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
  .list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
    max-height: 320px;
    overflow-y: auto;
  }
  .row {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 8px 10px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
  }
  .row.playing {
    outline: 1px solid color-mix(in srgb, var(--nx-accent) 50%, transparent);
  }
  .playbtn {
    background: transparent;
    border: none;
    color: var(--nx-text);
    font-size: 14px;
    width: 28px;
  }
  .info {
    display: flex;
    flex-direction: column;
    min-width: 0;
  }
  .nm {
    font-size: 13px;
    font-weight: 600;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .sub {
    font-size: 11px;
    color: var(--nx-text-2);
  }
  .two {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: var(--nx-gap);
    align-items: start;
  }
  .note {
    font-size: 12px;
    color: var(--nx-text-2);
    margin: 4px 0;
  }
</style>
