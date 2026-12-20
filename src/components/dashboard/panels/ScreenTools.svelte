<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { open } from "@tauri-apps/plugin-dialog";
  import { screentools } from "../../../lib/stores/screentools.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import Panel from "../../shared/Panel.svelte";

  let unlisten: (() => void) | undefined;

  const hasVi = $derived(screentools.languages.some((l) => l.toLowerCase().startsWith("vi")));
  const hasEn = $derived(screentools.languages.some((l) => l.toLowerCase().startsWith("en")));

  async function pickFile() {
    const sel = await open({
      multiple: false,
      filters: [{ name: "Images", extensions: ["png", "jpg", "jpeg", "bmp", "gif", "webp"] }],
    });
    if (typeof sel === "string") await screentools.import(sel);
  }

  function copyText(t: string) {
    void navigator.clipboard.writeText(t);
  }

  onMount(async () => {
    await Promise.all([screentools.load(), screentools.loadLanguages()]);
    try {
      unlisten = await listen(EVENTS.shelfChanged, () => screentools.load());
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => unlisten?.());
</script>

<Panel title="Capture">
  <div class="bar">
    <button class="primary" disabled={screentools.busy} onclick={() => screentools.capture()}>
      Nhận ảnh từ clipboard
    </button>
    <button class="ghost" onclick={pickFile}>Nhập ảnh…</button>
    <button class="ghost" disabled={screentools.items.length === 0} onclick={() => screentools.clear()}>
      Dọn tất cả
    </button>
  </div>
  <p class="note">
    Chụp màn hình bằng <strong>Win+Shift+S</strong> (Snipping Tool) rồi bấm "Nhận ảnh từ
    clipboard". NEXORA không tự chiếm phím chụp hệ thống.
  </p>
  <p class="note">
    Ngôn ngữ OCR khả dụng: {#if screentools.languages.length}{screentools.languages.join(", ")}
    {:else}không đọc được từ hệ thống{/if}.
    {#if !hasVi}<span class="warn">— thiếu gói tiếng Việt (vi)</span>{/if}
  </p>
</Panel>

{#if screentools.error}<p class="err">{screentools.error}</p>{/if}

<Panel title="Shelf">
  {#if screentools.items.length === 0}
    <p class="note">Chưa có ảnh nào.</p>
  {:else}
    <div class="grid">
      {#each screentools.items as it (it.id)}
        <div class="card">
          {#if screentools.previews[it.id]}
            <img src={screentools.previews[it.id]} alt="screenshot" />
          {:else}
            <div class="ph">…</div>
          {/if}
          <div class="row">
            <button class="mini" disabled={!hasVi || screentools.busy} onclick={() => screentools.ocr(it.id, "vi")}>OCR vi</button>
            <button class="mini" disabled={!hasEn || screentools.busy} onclick={() => screentools.ocr(it.id, "en")}>OCR en</button>
            <button class="mini del" onclick={() => screentools.remove(it.id)}>Xoá</button>
          </div>
          {#if it.ocr_text != null}
            <div class="ocrhead">
              <span>OCR ({it.ocr_lang})</span>
              <button class="mini" onclick={() => copyText(it.ocr_text ?? "")}>Copy</button>
            </div>
            <textarea class="ocr" readonly value={it.ocr_text}></textarea>
          {/if}
        </div>
      {/each}
    </div>
  {/if}
</Panel>

<style>
  .bar {
    display: flex;
    gap: 8px;
    flex-wrap: wrap;
  }
  button {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    font-size: 13px;
    font-weight: 600;
    border: 1px solid transparent;
    cursor: pointer;
  }
  button:disabled {
    opacity: 0.5;
    cursor: default;
  }
  .primary {
    background: var(--nx-accent);
    color: #0a0a0c;
  }
  .ghost {
    background: transparent;
    color: var(--nx-text);
    border-color: rgba(255, 255, 255, 0.14);
  }
  .note {
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
    margin: 12px 0 0;
  }
  .warn {
    color: var(--nx-warning);
  }
  .err {
    margin: 4px 0;
    font-size: 12px;
    color: var(--nx-danger);
  }
  .grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
    gap: 14px;
  }
  .card {
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
    padding: 10px;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .card img {
    width: 100%;
    height: 120px;
    object-fit: cover;
    border-radius: 8px;
    background: #000;
  }
  .ph {
    height: 120px;
    display: flex;
    align-items: center;
    justify-content: center;
    color: var(--nx-text-2);
    background: var(--nx-card);
    border-radius: 8px;
  }
  .row {
    display: flex;
    gap: 6px;
  }
  .mini {
    padding: 6px 10px;
    font-size: 12px;
    background: var(--nx-card);
    color: var(--nx-text);
    border: 1px solid rgba(255, 255, 255, 0.1);
  }
  .mini:hover:not(:disabled) {
    border-color: var(--nx-accent);
  }
  .mini.del:hover {
    color: var(--nx-danger);
    border-color: var(--nx-danger);
  }
  .ocrhead {
    display: flex;
    align-items: center;
    justify-content: space-between;
    font-size: 11px;
    color: var(--nx-text-2);
  }
  .ocr {
    width: 100%;
    min-height: 70px;
    resize: vertical;
    font-size: 12px;
    padding: 8px;
    border-radius: 8px;
    border: 1px solid rgba(255, 255, 255, 0.1);
    background: var(--nx-card);
    color: var(--nx-text);
    user-select: text;
    font-family: inherit;
  }
</style>
