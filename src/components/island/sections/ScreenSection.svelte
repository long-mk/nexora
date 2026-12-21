<script lang="ts">
  import { onMount } from "svelte";
  import { screentools } from "../../../lib/stores/screentools.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(async () => {
    await screentools.load();
    if (screentools.languages.length === 0) await screentools.loadLanguages();
  });
  const hasVi = $derived(screentools.languages.some((l) => l.toLowerCase().startsWith("vi")));
  const items = $derived(screentools.items.slice(0, island.vertical ? 2 : 3));
</script>

<button class="primary" disabled={screentools.busy} onclick={() => screentools.capture()}>⬇ Nhận clipboard</button>

{#if items.length === 0}
  <div class="empty">Win+Shift+S rồi bấm Nhận.</div>
{:else}
  <div class="row">
    {#each items as it (it.id)}
      <div class="thumb">
        {#if screentools.previews[it.id]}<img src={screentools.previews[it.id]} alt="" />{:else}<div class="ph">…</div>{/if}
        <div class="mini">
          <button class="a" disabled={!hasVi} onclick={() => screentools.ocr(it.id, "vi")}>vi</button>
          <button class="a" onclick={() => screentools.ocr(it.id, "en")}>en</button>
          <button class="a del" onclick={() => screentools.remove(it.id)}>✕</button>
        </div>
      </div>
    {/each}
  </div>
{/if}

<style>
  .primary { width: 100%; padding: 7px; border-radius: var(--nx-radius-sm); background: var(--nx-accent); color: #0a0a0c; font-weight: 600; font-size: 12px; border: none; cursor: pointer; }
  .primary:disabled { opacity: .6; }
  .empty { font-size: 11px; color: var(--nx-text-2); text-align: center; padding: 8px 0; }
  .row { display: flex; gap: 6px; margin-top: 8px; }
  .thumb { flex: 1; display: flex; flex-direction: column; gap: 4px; }
  .thumb img, .ph { width: 100%; height: 48px; object-fit: cover; border-radius: 6px; background: var(--nx-bg-2); display: flex; align-items: center; justify-content: center; color: var(--nx-text-2); }
  .mini { display: flex; gap: 3px; justify-content: center; }
  .a { font-size: 10px; padding: 2px 6px; border-radius: 6px; background: var(--nx-bg-2); border: 1px solid rgba(255,255,255,0.08); color: var(--nx-text); cursor: pointer; }
  .a:disabled { opacity: .5; }
  .a.del:hover { color: var(--nx-danger); }
</style>
