<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { getCurrentWebview } from "@tauri-apps/api/webview";
  import { shelf } from "../../../lib/stores/shelf.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import { formatBytes } from "../../../lib/format";
  import Panel from "../../shared/Panel.svelte";

  let unlisten: (() => void) | undefined;
  let unDrag: (() => void) | undefined;
  let dragging = $state(false);
  let editingId = $state<number | null>(null);
  let editVal = $state("");

  onMount(async () => {
    await shelf.load();
    try {
      unDrag = await getCurrentWebview().onDragDropEvent((e) => {
        const p = e.payload;
        if (p.type === "enter" || p.type === "over") dragging = true;
        else if (p.type === "leave") dragging = false;
        else if (p.type === "drop") {
          dragging = false;
          void shelf.add(p.paths);
        }
      });
    } catch {
      /* non-Tauri preview */
    }
    try {
      unlisten = await listen(EVENTS.shelfChanged, () => shelf.load());
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => {
    unlisten?.();
    unDrag?.();
  });

  function startEdit(id: number, current: string) {
    editingId = id;
    editVal = current;
  }
  function commitEdit(id: number) {
    void shelf.setGroup(id, editVal.trim());
    editingId = null;
  }
</script>

<Panel title="File Shelf">
  <div class="drop" class:over={dragging}>
    Kéo-thả tệp vào cửa sổ này để đưa vào khay tạm.
  </div>

  {#if shelf.error}<p class="err">{shelf.error}</p>{/if}

  {#if shelf.items.length === 0}
    <p class="note">Khay đang trống.</p>
  {:else}
    <ul class="list">
      {#each shelf.items as f (f.id)}
        <li class="row">
          <div class="info">
            <span class="nm">{f.name}</span>
            <span class="meta">
              {formatBytes(f.size)} · {new Date(f.added_at).toLocaleString()}
            </span>
            {#if editingId === f.id}
              <input
                class="grp"
                bind:value={editVal}
                placeholder="tên nhóm"
                onkeydown={(e) => e.key === "Enter" && commitEdit(f.id)}
                onblur={() => commitEdit(f.id)}
              />
            {:else if f.group}
              <span class="tag">{f.group}</span>
            {/if}
          </div>
          <div class="acts">
            <button class="a" title="Mở bằng ứng dụng mặc định" onclick={() => shelf.open(f.id)}>↗</button>
            <button class="a" title="Hiện trong thư mục" onclick={() => shelf.reveal(f.id)}>📂</button>
            <button class="a" title="Gán nhóm" onclick={() => startEdit(f.id, f.group)}>🏷</button>
            <button class="a del" title="Bỏ khỏi khay (KHÔNG xoá tệp gốc)" onclick={() => shelf.remove(f.id)}>✕</button>
          </div>
        </li>
      {/each}
    </ul>
    <div class="foot">
      <button class="danger" onclick={() => shelf.clear()}>Dọn khay (không xoá tệp)</button>
    </div>
  {/if}

  <p class="note">
    “Bỏ khỏi khay” chỉ gỡ tham chiếu khỏi NEXORA — <strong>tệp gốc trên đĩa không bị xoá</strong>.
    NEXORA không cung cấp tuỳ chọn xoá tệp gốc ở khay để tránh mất dữ liệu ngoài ý muốn.
  </p>
</Panel>

<style>
  .drop {
    padding: 22px;
    text-align: center;
    border: 1.5px dashed rgba(255, 255, 255, 0.18);
    border-radius: var(--nx-radius-card);
    color: var(--nx-text-2);
    font-size: 13px;
    transition: border-color 0.15s ease, background 0.15s ease;
  }
  .drop.over {
    border-color: var(--nx-accent);
    background: color-mix(in srgb, var(--nx-accent) 10%, transparent);
    color: var(--nx-text);
  }
  .list {
    list-style: none;
    margin: 14px 0 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 10px 12px;
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
  }
  .info {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
  }
  .nm {
    font-size: 14px;
    font-weight: 600;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .meta {
    font-size: 11px;
    color: var(--nx-text-2);
  }
  .tag {
    align-self: flex-start;
    font-size: 11px;
    padding: 1px 8px;
    border-radius: 999px;
    background: color-mix(in srgb, var(--nx-accent) 22%, transparent);
    color: var(--nx-text);
    margin-top: 2px;
  }
  .grp {
    margin-top: 4px;
    padding: 4px 8px;
    border-radius: 8px;
    border: 1px solid var(--nx-accent);
    background: var(--nx-card);
    color: var(--nx-text);
    font-size: 12px;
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
    margin-top: 12px;
  }
  .danger {
    padding: 7px 12px;
    border-radius: var(--nx-radius-sm);
    font-size: 12px;
    font-weight: 600;
    background: color-mix(in srgb, var(--nx-danger) 16%, transparent);
    color: var(--nx-danger);
    border: 1px solid color-mix(in srgb, var(--nx-danger) 45%, transparent);
  }
  .err {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--nx-danger);
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
</style>
