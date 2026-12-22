<script lang="ts">
  import { onMount } from "svelte";
  import { screentools } from "../../../lib/stores/screentools.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => {
    void screentools.load();
  });
  const items = $derived(screentools.items.slice(0, island.vertical ? 3 : 4));
  const count = $derived(screentools.items.length);

  function ago(ts: number, now: number) {
    const s = Math.floor((now - ts) / 1000);
    if (s < 45) return "vừa xong";
    const m = Math.floor(s / 60);
    if (m < 60) return m + " phút trước";
    const h = Math.floor(m / 60);
    if (h < 24) return h + " giờ trước";
    return Math.floor(h / 24) + " ngày trước";
  }
</script>

<div class="box">
  <div class="head">
    <span class="ttl">📷 Screenshots</span>
    <span class="cnt">{count}</span>
  </div>

  {#if count === 0}
    <div class="empty">Chưa có ảnh — tự lưu khi bạn chụp.</div>
  {:else}
    <ul class="list">
      {#each items as it (it.path)}
        <li class="it">
          <span class="dot"></span>
          <span class="tm">{ago(it.created_at, island.now)}</span>
          <span class="tag">{it.width}×{it.height}</span>
        </li>
      {/each}
    </ul>
    {#if count > items.length}<div class="more">+{count - items.length} nữa · mở Screen Tools để xem</div>{/if}
  {/if}
</div>

<style>
  .box { display: flex; flex-direction: column; gap: 6px; }
  .head { display: flex; align-items: center; justify-content: space-between; }
  .ttl { font-size: 12px; font-weight: 700; }
  .cnt { font-size: 11px; color: var(--nx-accent); background: color-mix(in srgb, var(--nx-accent) 18%, transparent); padding: 1px 7px; border-radius: 999px; font-variant-numeric: tabular-nums; }
  .empty { font-size: 11px; color: var(--nx-text-2); line-height: 1.4; }
  .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
  .it { display: flex; align-items: center; gap: 6px; font-size: 11px; color: var(--nx-text); }
  .dot { width: 6px; height: 6px; border-radius: 50%; background: var(--nx-text-2); flex-shrink: 0; }
  .tm { flex: 1; }
  .tag { font-size: 10px; color: var(--nx-text-2); }
  .more { font-size: 10px; color: var(--nx-text-2); }
</style>
