<script lang="ts">
  import { onMount } from "svelte";
  import { notifications } from "../../../lib/stores/notifications.svelte";
  import { island } from "../../../lib/stores/island.svelte";

  onMount(() => notifications.load());
  const items = $derived(notifications.items.slice(0, island.vertical ? 2 : 3));
</script>

<div class="head">
  <span class="ttl">Notifications</span>
  <label class="dnd">
    <input type="checkbox" checked={notifications.dnd} onchange={(e) => notifications.setDnd((e.target as HTMLInputElement).checked)} />
    DND
  </label>
</div>

{#if items.length === 0}
  <div class="empty">Không có thông báo.</div>
{:else}
  <ul class="list" class:vertical={island.vertical}>
    {#each items as n (n.id)}
      <li class="it" class:unread={!n.read}>
        <div class="body">
          <div class="t">{n.title}</div>
          {#if n.body}<div class="b">{n.body}</div>{/if}
        </div>
        <button class="x" onclick={() => notifications.dismiss(n.id)} aria-label="Bỏ qua">✕</button>
      </li>
    {/each}
  </ul>
  {#if notifications.unread > 0}
    <button class="mark" onclick={() => notifications.markAllRead()}>Đọc hết ({notifications.unread})</button>
  {/if}
{/if}

<style>
  .head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; }
  .ttl { font-size: 12px; font-weight: 700; }
  .dnd { font-size: 10px; color: var(--nx-text-2); display: flex; gap: 4px; align-items: center; }
  .empty { font-size: 11px; color: var(--nx-text-2); padding: 6px 0; text-align: center; }
  .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 5px; }
  .it { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 6px 8px; background: var(--nx-bg-2); border-radius: var(--nx-radius-sm); }
  .it.unread { border-left: 2px solid var(--nx-accent); }
  .body { min-width: 0; }
  .t { font-size: 12px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .b { font-size: 10px; color: var(--nx-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .x { background: none; border: none; color: var(--nx-text-2); cursor: pointer; font-size: 12px; }
  .mark { margin-top: 6px; width: 100%; padding: 5px; border-radius: var(--nx-radius-sm); background: transparent; border: 1px solid rgba(255,255,255,0.12); color: var(--nx-text); font-size: 11px; cursor: pointer; }
  .list.vertical .it { align-items: flex-start; }
  .list.vertical .t { white-space: normal; display: -webkit-box; -webkit-line-clamp: 1; line-clamp: 1; -webkit-box-orient: vertical; }
  .list.vertical .b { white-space: normal; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; }
</style>
