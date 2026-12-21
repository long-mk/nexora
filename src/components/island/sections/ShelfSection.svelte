<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { getCurrentWebview } from "@tauri-apps/api/webview";
  import { shelf } from "../../../lib/stores/shelf.svelte";

  let unDrag: (() => void) | undefined;
  let dragging = $state(false);

  onMount(async () => {
    await shelf.load();
    try {
      unDrag = await getCurrentWebview().onDragDropEvent((e) => {
        const p = e.payload;
        if (p.type === "enter" || p.type === "over") dragging = true;
        else if (p.type === "leave") dragging = false;
        else if (p.type === "drop") { dragging = false; void shelf.add(p.paths); }
      });
    } catch { /* ignore */ }
  });
  onDestroy(() => unDrag?.());
</script>

<div class="drop" class:over={dragging}>
  <div class="ttl">⤓ Drop files here</div>
  <div class="sub">click chip to open · right-click to remove</div>
</div>
{#if shelf.items.length}
  <div class="chips">
    {#each shelf.items.slice(0, 8) as f (f.id)}
      <button class="chip" title={f.name} onclick={() => shelf.open(f.id)} oncontextmenu={(e) => { e.preventDefault(); shelf.remove(f.id); }}>
        {f.name.length > 12 ? f.name.slice(0, 11) + "…" : f.name}
      </button>
    {/each}
  </div>
{/if}

<style>
  .drop {
    border: 1.5px dashed rgba(255, 255, 255, 0.18);
    border-radius: var(--nx-radius-card);
    padding: 12px;
    text-align: center;
    transition: border-color .15s, background .15s;
  }
  .drop.over { border-color: var(--nx-accent); background: color-mix(in srgb, var(--nx-accent) 12%, transparent); }
  .ttl { font-size: 12px; font-weight: 600; }
  .sub { font-size: 10px; color: var(--nx-text-2); }
  .chips { display: flex; gap: 5px; flex-wrap: wrap; margin-top: 8px; }
  .chip {
    font-size: 10px; padding: 4px 8px; border-radius: 7px;
    background: var(--nx-bg-2); border: 1px solid rgba(255,255,255,0.08); color: var(--nx-text); cursor: pointer;
  }
  .chip:hover { border-color: var(--nx-accent); }
</style>
