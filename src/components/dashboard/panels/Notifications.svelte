<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { notifications } from "../../../lib/stores/notifications.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import Panel from "../../shared/Panel.svelte";

  let unlisten: (() => void) | undefined;

  function prioLabel(p: number): string {
    return p >= 2 ? "Cao" : p === 1 ? "Bình thường" : "Thấp";
  }

  onMount(async () => {
    await notifications.load();
    try {
      unlisten = await listen(EVENTS.notificationReceived, () => notifications.refresh());
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => unlisten?.());
</script>

<Panel title="Do Not Disturb">
  <div class="row">
    <div>
      <div class="name">Không làm phiền</div>
      <div class="sub">Khi bật, thông báo vẫn được lưu nhưng không nổi lên Island.</div>
    </div>
    <label class="switch">
      <input type="checkbox" checked={notifications.dnd} onchange={(e) => notifications.setDnd((e.target as HTMLInputElement).checked)} />
      <span class="slider"></span>
    </label>
  </div>
  <p class="note">
    NEXORA hiển thị <strong>trung tâm thông báo của chính nó</strong> (các sự kiện thật do app
    phát ra). Việc đọc toast của <em>ứng dụng khác</em> trên Windows cần bản cài đặt có package +
    quyền hệ thống — NEXORA không giả đọc chúng.
  </p>
</Panel>

<Panel title="Inbox">
  <div class="bar">
    <span class="badge">{notifications.unread} chưa đọc</span>
    <div class="grow"></div>
    <button class="ghost" onclick={() => notifications.markAllRead()}>Đánh dấu đã đọc</button>
    <button class="danger" onclick={() => notifications.clear()}>Xoá tất cả</button>
  </div>

  {#if notifications.loading && notifications.items.length === 0}
    <p class="note">Đang tải…</p>
  {:else if notifications.items.length === 0}
    <p class="note">Chưa có thông báo nào.</p>
  {:else}
    <ul class="list">
      {#each notifications.items as n (n.id)}
        <li class="item" class:unread={!n.read}>
          <div class="body">
            <div class="top">
              <span class="src">{n.source}</span>
              <span class="prio" class:hi={n.priority >= 2} class:norm={n.priority === 1}>{prioLabel(n.priority)}</span>
              <span class="time">{new Date(n.created_at).toLocaleString()}</span>
            </div>
            <div class="title">{n.title}</div>
            {#if n.body}<div class="text">{n.body}</div>{/if}
          </div>
          <div class="acts">
            {#if !n.read}
              <button class="a" title="Đã đọc" onclick={() => notifications.markRead(n.id)}>✓</button>
            {/if}
            <button class="a del" title="Bỏ" onclick={() => notifications.dismiss(n.id)}>✕</button>
          </div>
        </li>
      {/each}
    </ul>
  {/if}
</Panel>

<style>
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
  }
  .name {
    font-size: 14px;
    font-weight: 600;
  }
  .sub {
    font-size: 12px;
    color: var(--nx-text-2);
    margin-top: 2px;
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
  .bar {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-bottom: 12px;
  }
  .grow {
    flex: 1;
  }
  .badge {
    font-size: 12px;
    padding: 3px 10px;
    border-radius: 999px;
    background: color-mix(in srgb, var(--nx-accent) 20%, transparent);
    color: var(--nx-text);
  }
  button {
    padding: 7px 12px;
    border-radius: var(--nx-radius-sm);
    font-size: 12px;
    font-weight: 600;
    border: 1px solid transparent;
    cursor: pointer;
  }
  .ghost {
    background: transparent;
    color: var(--nx-text);
    border-color: rgba(255, 255, 255, 0.14);
  }
  .danger {
    background: color-mix(in srgb, var(--nx-danger) 16%, transparent);
    color: var(--nx-danger);
    border-color: color-mix(in srgb, var(--nx-danger) 45%, transparent);
  }
  .list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
    max-height: 420px;
    overflow-y: auto;
  }
  .item {
    display: flex;
    justify-content: space-between;
    gap: 10px;
    padding: 10px 12px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
  }
  .item.unread {
    border-left: 3px solid var(--nx-accent);
  }
  .body {
    min-width: 0;
    flex: 1;
  }
  .top {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 11px;
    color: var(--nx-text-2);
  }
  .src {
    text-transform: uppercase;
    letter-spacing: 0.5px;
  }
  .prio {
    padding: 1px 7px;
    border-radius: 999px;
    background: var(--nx-card);
  }
  .prio.norm {
    color: var(--nx-blue);
  }
  .prio.hi {
    color: var(--nx-danger);
  }
  .time {
    margin-left: auto;
  }
  .title {
    font-size: 14px;
    font-weight: 600;
    margin-top: 4px;
  }
  .text {
    font-size: 12px;
    color: var(--nx-text-2);
    margin-top: 2px;
    user-select: text;
  }
  .acts {
    display: flex;
    gap: 4px;
    flex-shrink: 0;
  }
  .a {
    background: transparent;
    border: none;
    color: var(--nx-text-2);
    font-size: 14px;
    padding: 4px 6px;
  }
  .a:hover {
    color: var(--nx-text);
  }
  .a.del:hover {
    color: var(--nx-danger);
  }
  .switch {
    position: relative;
    display: inline-block;
    width: 40px;
    height: 22px;
    flex-shrink: 0;
  }
  .switch input {
    opacity: 0;
    width: 0;
    height: 0;
  }
  .slider {
    position: absolute;
    inset: 0;
    background: #3a3c45;
    border-radius: 999px;
    transition: background 0.2s ease;
  }
  .slider::before {
    content: "";
    position: absolute;
    height: 16px;
    width: 16px;
    left: 3px;
    top: 3px;
    background: #fff;
    border-radius: 50%;
    transition: transform 0.2s ease;
  }
  input:checked + .slider {
    background: var(--nx-accent);
  }
  input:checked + .slider::before {
    transform: translateX(18px);
  }
</style>
