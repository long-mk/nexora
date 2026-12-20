<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { clipboard as store } from "../../../lib/stores/clipboard.svelte";
  import { modules } from "../../../lib/stores/modules.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import Panel from "../../shared/Panel.svelte";
  import ClipThumb from "./ClipThumb.svelte";

  let unlisten: (() => void) | undefined;
  let enabled = $derived(modules.modules.some((m) => m.id === "clipboard" && m.enabled));
  let confirmClear = $state(false);

  onMount(async () => {
    await store.load();
    try {
      unlisten = await listen(EVENTS.clipboardItemAdded, () => {
        if (enabled) void store.refresh();
      });
    } catch {
      /* non-Tauri preview */
    }
  });
  onDestroy(() => unlisten?.());

  function toggleModule() {
    void modules.toggle("clipboard", !enabled).then(() => store.refresh());
  }
</script>

<div class="bar">
  <label class="switch" title="Bật/tắt lịch sử clipboard">
    <input type="checkbox" checked={enabled} onchange={toggleModule} />
    <span class="slider"></span>
  </label>
  <span class="hint">
    {enabled ? "Đang ghi lịch sử" : "Tắt — bật để ghi clipboard"}
  </span>
  {#if enabled}
    <label class="pause">
      <input type="checkbox" checked={store.paused} onchange={(e) => store.setPaused((e.target as HTMLInputElement).checked)} />
      Tạm dừng
    </label>
  {/if}
</div>

<Panel title="Clipboard history">
  {#if !enabled}
    <p class="note">
      Lịch sử clipboard **tắt theo mặc định** vì lý do riêng tư. Bật công tắc ở trên để NEXORA
      ghi lại text/ảnh đã copy. Dữ liệu chỉ nằm trên máy bạn và không bị ghi ra log.
    </p>
  {:else}
    <input
      class="search"
      type="text"
      placeholder="Tìm trong clipboard…"
      value={store.query}
      oninput={(e) => store.search((e.target as HTMLInputElement).value)}
    />
    {#if store.loading}
      <p class="note">Đang tải…</p>
    {:else if store.items.length === 0}
      <p class="note">Chưa có mục nào. Hãy copy thử văn bản hoặc ảnh.</p>
    {:else}
      <ul class="list">
        {#each store.items as it (it.id)}
          <li class="item" class:pinned={it.pinned}>
            <div class="main">
              {#if it.kind === "text"}
                <button class="text" onclick={() => store.copy(it.id)} title="Nhấn để copy lại">{it.text}</button>
              {:else}
                <button class="imgbtn" onclick={() => store.copy(it.id)} title="Nhấn để copy lại">
                  <ClipThumb id={it.id} />
                </button>
              {/if}
            </div>
            <div class="acts">
              <button class="a" title="Ghim" onclick={() => store.pin(it.id, !it.pinned)}>
                {it.pinned ? "★" : "☆"}
              </button>
              <button class="a" title="Copy lại" onclick={() => store.copy(it.id)}>⧉</button>
              <button class="a del" title="Xoá khỏi lịch sử" onclick={() => store.remove(it.id)}>🗑</button>
            </div>
          </li>
        {/each}
      </ul>
      <div class="foot">
        <button class="ghost" onclick={() => (confirmClear = true)}>Dọn lịch sử</button>
        {#if confirmClear}
          <button class="danger" onclick={() => { store.clear(true); confirmClear = false; }}>Xoá mục không ghim</button>
          <button class="danger" onclick={() => { store.clear(false); confirmClear = false; }}>Xoá tất cả</button>
          <button class="ghost" onclick={() => (confirmClear = false)}>Huỷ</button>
        {/if}
      </div>
    {/if}
  {/if}
</Panel>

<style>
  .bar {
    display: flex;
    align-items: center;
    gap: 12px;
    margin-bottom: 14px;
  }
  .hint {
    font-size: 13px;
    color: var(--nx-text-2);
  }
  .pause {
    margin-left: auto;
    font-size: 13px;
    display: flex;
    align-items: center;
    gap: 6px;
    color: var(--nx-text-2);
  }
  .search {
    width: 100%;
    padding: 9px 12px;
    border-radius: var(--nx-radius-sm);
    border: 1px solid rgba(255, 255, 255, 0.12);
    background: var(--nx-bg-2);
    color: var(--nx-text);
    margin-bottom: 12px;
    user-select: text;
  }
  .list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .item {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 10px 12px;
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
    border: 1px solid transparent;
  }
  .item.pinned {
    border-color: color-mix(in srgb, var(--nx-accent) 45%, transparent);
  }
  .main {
    min-width: 0;
    flex: 1;
  }
  .text {
    display: block;
    width: 100%;
    text-align: left;
    margin: 0;
    font-size: 13px;
    font-family: ui-monospace, "Segoe UI Mono", monospace;
    white-space: pre-wrap;
    word-break: break-word;
    max-height: 90px;
    overflow: hidden;
    cursor: pointer;
    background: transparent;
    border: none;
    color: var(--nx-text);
    user-select: text;
  }
  .imgbtn {
    background: none;
    border: none;
    padding: 0;
    cursor: pointer;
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
    font-size: 15px;
    padding: 4px 6px;
    border-radius: 8px;
  }
  .a:hover {
    background: var(--nx-card);
    color: var(--nx-text);
  }
  .a.del:hover {
    color: var(--nx-danger);
  }
  .foot {
    display: flex;
    gap: 8px;
    margin-top: 12px;
    flex-wrap: wrap;
  }
  button.ghost,
  button.danger {
    padding: 7px 12px;
    border-radius: var(--nx-radius-sm);
    font-size: 12px;
    font-weight: 600;
    border: 1px solid transparent;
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
  .note {
    font-size: 13px;
    line-height: 1.6;
    color: var(--nx-text-2);
  }
  .switch {
    position: relative;
    display: inline-block;
    width: 40px;
    height: 22px;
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
