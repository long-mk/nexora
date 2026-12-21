<script lang="ts">
  import { onMount } from "svelte";
  import { clipboard } from "../../../lib/stores/clipboard.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => clipboard.load());
  const items = $derived(clipboard.items.slice(0, island.vertical ? 2 : 3));
</script>

<div class="head">
  <span class="ttl">Clipboard</span>
  <label class="pz">
    <input type="checkbox" checked={clipboard.paused} onchange={(e) => clipboard.setPaused((e.target as HTMLInputElement).checked)} />
    Pause
  </label>
</div>

{#if items.length === 0}
  <div class="empty">Chưa có mục.</div>
{:else}
  <ul class="list" class:vertical={island.vertical}>
    {#each items as it (it.id)}
      <li class="it">
        <button class="main" onclick={() => clipboard.copy(it.id)} title="Copy lại">
          {#if it.kind === "text"}<span class="tx">{it.text}</span>
          {:else}<span class="img">🖼 ảnh</span>{/if}
        </button>
        <div class="acts">
          <button class="a" onclick={() => clipboard.pin(it.id, !it.pinned)} aria-label="Ghim">{it.pinned ? "★" : "☆"}</button>
          <button class="a del" onclick={() => clipboard.remove(it.id)} aria-label="Xoá">✕</button>
        </div>
      </li>
    {/each}
  </ul>
{/if}

<style>
  .head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; }
  .ttl { font-size: 12px; font-weight: 700; }
  .pz { font-size: 10px; color: var(--nx-text-2); display: flex; gap: 4px; align-items: center; }
  .empty { font-size: 11px; color: var(--nx-text-2); padding: 6px 0; text-align: center; }
  .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 5px; }
  .it { display: flex; align-items: center; gap: 6px; background: var(--nx-bg-2); border-radius: var(--nx-radius-sm); padding: 5px 7px; }
  .main { flex: 1; min-width: 0; background: none; border: none; text-align: left; cursor: pointer; color: var(--nx-text); }
  .tx { font-size: 11px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; display: block; }
  .img { font-size: 11px; }
  .acts { display: flex; gap: 2px; }
  .a { background: none; border: none; color: var(--nx-text-2); cursor: pointer; font-size: 12px; padding: 2px 4px; }
  .a.del:hover { color: var(--nx-danger); }
  .list.vertical .it { align-items: flex-start; }
  .list.vertical .tx { white-space: normal; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; }
</style>
