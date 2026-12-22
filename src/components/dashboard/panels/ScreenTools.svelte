<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { open, confirm } from "@tauri-apps/plugin-dialog";
  import { screentools } from "../../../lib/stores/screentools.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import { api } from "../../../lib/api";
  import type { ScreenshotItem } from "../../../lib/types";
  import Panel from "../../shared/Panel.svelte";

  const unlisteners: (() => void)[] = [];
  const VIEW_KEY = "nx_shot_view";
  let status = $state("");

  // Lightbox viewer.
  let viewer = $state<{ path: string; url: string; item: ScreenshotItem } | null>(null);
  let loadingView = $state(false);

  // Zoom-to-cursor. `fitW` = the width the image renders at when fit-to-view (zoom = 1).
  let scrollEl = $state<HTMLDivElement | null>(null);
  let imgEl = $state<HTMLImageElement | null>(null);
  let natW = $state(0);
  let natH = $state(0);
  let fitW = $state(0);
  let zoom = $state(1);

  function computeFit() {
    if (!scrollEl || !natW || !natH) return;
    const availW = Math.max(80, scrollEl.clientWidth - 20);
    const availH = Math.max(80, scrollEl.clientHeight - 20);
    const s = Math.min(availW / natW, availH / natH, 1); // never upscale past native
    fitW = natW * s;
  }

  function clampZoom(z: number) {
    // 1 = fit-to-view (never zoom out below the fitted size); up to 8×.
    return Math.min(8, Math.max(1, z));
  }

  // Zoom keeping the image point under (clientX, clientY) fixed — measured from the image's real
  // rect so it works even when the image is centered (not anchored to the scroll origin).
  function zoomAt(factor: number, clientX: number, clientY: number) {
    const el = scrollEl;
    const img = imgEl;
    if (!el || !img) return;
    const old = zoom;
    const next = clampZoom(old * factor);
    if (next === old) return;
    const elRect = el.getBoundingClientRect();
    const rect = img.getBoundingClientRect();
    const fx = (clientX - rect.left) / rect.width; // fraction across the image under the cursor
    const fy = (clientY - rect.top) / rect.height;
    zoom = next;
    requestAnimationFrame(() => {
      const r2 = img.getBoundingClientRect(); // new rendered size, scroll not yet adjusted
      const imgContentLeft = el.scrollLeft + (r2.left - elRect.left);
      const imgContentTop = el.scrollTop + (r2.top - elRect.top);
      el.scrollLeft = imgContentLeft + fx * r2.width - (clientX - elRect.left);
      el.scrollTop = imgContentTop + fy * r2.height - (clientY - elRect.top);
    });
  }

  // Button zoom: anchor at the image centre (no cursor).
  function zoomBy(up: boolean) {
    const el = scrollEl;
    const img = imgEl;
    if (!el || !img) {
      zoom = clampZoom(zoom * (up ? 1.25 : 0.8));
      return;
    }
    const r = img.getBoundingClientRect();
    zoomAt(up ? 1.25 : 0.8, r.left + r.width / 2, r.top + r.height / 2);
  }

  function onImgWheel(e: WheelEvent) {
    e.preventDefault();
    // Smooth for both mouse wheel and trackpad pinch: proportional to delta.
    const factor = Math.exp(-e.deltaY * 0.0015);
    zoomAt(factor, e.clientX, e.clientY);
  }

  // Double-click toggles between fit-to-view and 2× at the click point.
  function toggleZoom(e: MouseEvent) {
    if (zoom > 1.01) {
      zoom = 1;
    } else {
      zoomAt(2, e.clientX, e.clientY);
    }
  }

  async function trashItem(it: ScreenshotItem) {
    const ok = await confirm(
      "Ảnh này sẽ được chuyển vào THÙNG RÁC Windows (khôi phục được từ thùng rác hệ thống). Tiếp tục?",
      { title: "Xoá ảnh?", kind: "warning", okLabel: "Chuyển vào thùng rác", cancelLabel: "Huỷ" }
    );
    if (!ok) return;
    await screentools.trash(it.path);
    status = "Đã chuyển vào Thùng rác Windows.";
    if (viewer && viewer.path === it.path) closeViewer();
  }

  async function openViewer(it: ScreenshotItem) {
    loadingView = true;
    zoom = 1;
    natW = 0;
    natH = 0;
    fitW = 0;
    try {
      const url = (await api.stThumb(it.path, 1600)) ?? screentools.previews[it.path] ?? "";
      viewer = { path: it.path, url, item: it };
    } finally {
      loadingView = false;
    }
  }
  function closeViewer() {
    viewer = null;
  }
  function onBackdrop(e: MouseEvent | KeyboardEvent) {
    if (e.type === "keydown") {
      if ((e as KeyboardEvent).key === "Escape") closeViewer();
      return;
    }
    if (e.target === e.currentTarget) closeViewer();
  }
  function onKey(e: KeyboardEvent) {
    if (e.key === "Escape" && viewer) closeViewer();
  }

  async function pickFile() {
    const sel = await open({
      multiple: false,
      filters: [{ name: "Images", extensions: ["png", "jpg", "jpeg", "bmp", "gif", "webp"] }],
    });
    if (typeof sel === "string") await screentools.import(sel);
  }

  onMount(async () => {
    await Promise.all([screentools.load(), screentools.loadDir(), screentools.loadRetention()]);
    try {
      unlisteners.push(await listen(EVENTS.shelfChanged, () => screentools.load()));
      unlisteners.push(await listen(EVENTS.settingsChanged, () => screentools.load()));
    } catch {
      /* ignore */
    }
    const pending = localStorage.getItem(VIEW_KEY);
    if (pending) {
      localStorage.removeItem(VIEW_KEY);
      const it = screentools.items.find((x) => x.path === pending);
      if (it) void openViewer(it);
    }
    window.addEventListener("keydown", onKey);
  });
  onDestroy(() => {
    unlisteners.forEach((u) => u());
    window.removeEventListener("keydown", onKey);
  });
</script>

<Panel title="Ảnh chụp màn hình">
  <label class="toggle">
    <span>Tự đưa vào thùng rác sau</span>
    <select value={String(screentools.retentionDays)} onchange={(e) => screentools.setRetention(Number((e.target as HTMLSelectElement).value))}>
      <option value="0">Không tự dọn</option>
      <option value="7">7 ngày</option>
      <option value="30">30 ngày</option>
      <option value="90">90 ngày</option>
    </select>
  </label>
  <div class="bar">
    <button class="ghost" onclick={pickFile}>Nhập ảnh vào thư mục…</button>
    <button class="ghost" onclick={() => screentools.load()}>↻ Làm mới</button>
  </div>
  <p class="note">
    Screen Tools đọc <strong>trực tiếp thư mục Screenshots của máy</strong> (mỗi ảnh chỉ có
    <strong>1 bản duy nhất</strong>). Thư mục:
    <span class="dir">{screentools.dir || "(đang xác định…)"}</span>
  </p>
  <p class="note">
    <strong>Xoá</strong> = chuyển chính file đó vào <strong>Thùng rác Windows</strong> (khôi phục được
    từ thùng rác hệ thống). Ảnh mới chụp bằng Win+Shift+S sẽ xuất hiện sau khi <strong>Làm mới</strong>.
  </p>
</Panel>

{#if screentools.error}<p class="err">{screentools.error}</p>{/if}
{#if status}<p class="status">{status}</p>{/if}

<Panel title={`Ảnh (${screentools.items.length})`}>
  {#if screentools.items.length === 0}
    <p class="note">Chưa có ảnh nào trong thư mục.</p>
  {:else}
    <div class="grid">
      {#each screentools.items as it (it.path)}
        <div class="card">
          <button class="thumbbtn" onclick={() => openViewer(it)} title="Xem lớn + phóng to">
            {#if screentools.previews[it.path]}
              <img src={screentools.previews[it.path]} alt="screenshot" />
            {:else}
              <div class="ph">…</div>
            {/if}
            <span class="zoom">🔍</span>
          </button>
          <div class="tag" title={it.name}>{it.name}</div>
          <div class="row">
            <button class="mini" onclick={() => openViewer(it)}>Xem</button>
            <button class="mini del" onclick={() => trashItem(it)}>Xoá</button>
          </div>
        </div>
      {/each}
    </div>
  {/if}
</Panel>

{#if viewer}
  <div
    class="backdrop"
    role="dialog"
    aria-modal="true"
    tabindex="-1"
    onclick={onBackdrop}
    onkeydown={onBackdrop}
  >
    <div class="lightbox">
      <div class="lbbar">
        <span class="lbttl">{viewer.item.name}</span>
        <div class="lbacts">
          <div class="zoomctl">
            <button class="mini" onclick={() => zoomBy(false)} aria-label="Thu nhỏ">−</button>
            <button class="mini zlbl" onclick={() => (zoom = 1)} title="Về 100%">{Math.round(zoom * 100)}%</button>
            <button class="mini" onclick={() => zoomBy(true)} aria-label="Phóng to">+</button>
          </div>
          <button class="mini del" onclick={() => trashItem(viewer!.item)}>Xoá</button>
          <button class="lbclose" onclick={closeViewer} aria-label="Đóng">✕</button>
        </div>
      </div>
      <div
        class="lbimg"
        bind:this={scrollEl}
        role="img"
        aria-label="Ảnh chụp — lăn chuột để phóng to theo con trỏ, nhấp đúp để bật/tắt"
        onwheel={onImgWheel}
        ondblclick={toggleZoom}
      >
        {#if loadingView}<div class="phbig">Đang tải…</div>
        {:else if viewer.url}
          <img
            src={viewer.url}
            alt="screenshot lớn"
            bind:this={imgEl}
            style="width:{fitW > 0 ? Math.round(fitW * zoom) + 'px' : 'auto'};max-width:{fitW > 0 ? 'none' : '100%'};max-height:{fitW > 0 ? 'none' : '66vh'};cursor:{zoom > 1 ? 'grab' : 'zoom-in'}"
            onload={(e) => {
              const t = e.currentTarget as HTMLImageElement;
              natW = t.naturalWidth;
              natH = t.naturalHeight;
              computeFit();
            }}
          />
        {:else}<div class="phbig">Không xem được ảnh</div>{/if}
      </div>
    </div>
  </div>
{/if}

<style>
  .toggle { display: flex; align-items: center; gap: 8px; font-size: 13px; margin-bottom: 10px; cursor: pointer; }
  select { padding: 5px 8px; border-radius: var(--nx-radius-sm); background: var(--nx-card); color: var(--nx-text); border: 1px solid rgba(255, 255, 255, 0.14); font-size: 13px; }
  .bar { display: flex; gap: 8px; flex-wrap: wrap; }
  button { padding: 9px 14px; border-radius: var(--nx-radius-sm); font-size: 13px; font-weight: 600; border: 1px solid transparent; cursor: pointer; }
  button:disabled { opacity: 0.5; cursor: default; }
  .ghost { background: transparent; color: var(--nx-text); border-color: rgba(255, 255, 255, 0.14); }
  .note { font-size: 12px; line-height: 1.5; color: var(--nx-text-2); margin: 12px 0 0; }
  .err { margin: 4px 0; font-size: 12px; color: var(--nx-danger); }
  .status { margin: 6px 0; font-size: 12px; color: var(--nx-text); white-space: pre-wrap; word-break: break-all; background: var(--nx-bg-2); border-radius: 8px; padding: 8px 10px; }
  .dir { font-family: ui-monospace, monospace; font-size: 11px; color: var(--nx-accent); word-break: break-all; }
  .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 14px; }
  .card { background: var(--nx-bg-2); border-radius: var(--nx-radius-sm); padding: 10px; display: flex; flex-direction: column; gap: 8px; }
  .thumbbtn { position: relative; padding: 0; border: none; background: none; cursor: zoom-in; border-radius: 8px; overflow: hidden; }
  .thumbbtn img { width: 100%; height: 120px; object-fit: cover; display: block; background: #000; }
  .zoom { position: absolute; right: 6px; bottom: 6px; background: rgba(0, 0, 0, 0.55); color: #fff; font-size: 12px; padding: 2px 6px; border-radius: 6px; }
  .tag { font-size: 11px; color: var(--nx-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .ph { height: 120px; display: flex; align-items: center; justify-content: center; color: var(--nx-text-2); background: var(--nx-card); border-radius: 8px; }
  .row { display: flex; gap: 6px; flex-wrap: wrap; }
  .mini { padding: 6px 10px; font-size: 12px; background: var(--nx-card); color: var(--nx-text); border: 1px solid rgba(255, 255, 255, 0.1); }
  .mini:hover:not(:disabled) { border-color: var(--nx-accent); }
  .mini.del:hover { color: var(--nx-danger); border-color: var(--nx-danger); }

  .backdrop { position: fixed; inset: 0; background: rgba(0, 0, 0, 0.72); display: flex; align-items: center; justify-content: center; z-index: 1000; padding: 24px; }
  .lightbox { background: var(--nx-bg); border: 1px solid rgba(255, 255, 255, 0.12); border-radius: 12px; max-width: min(1100px, 94vw); max-height: 92vh; width: 100%; display: flex; flex-direction: column; overflow: hidden; }
  .lbbar { display: flex; align-items: center; justify-content: space-between; padding: 10px 14px; border-bottom: 1px solid rgba(255, 255, 255, 0.1); gap: 10px; }
  .lbttl { font-size: 13px; font-weight: 700; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .lbacts { display: flex; align-items: center; gap: 6px; }
  .zoomctl { display: inline-flex; align-items: center; gap: 2px; background: var(--nx-card); border: 1px solid rgba(255, 255, 255, 0.12); border-radius: var(--nx-radius-sm); padding: 2px; }
  .zoomctl .mini { border: none; background: transparent; padding: 4px 10px; min-width: 34px; }
  .zoomctl .zlbl { font-variant-numeric: tabular-nums; }
  .lbclose { padding: 4px 10px; font-size: 16px; background: transparent; color: var(--nx-text); border: 1px solid rgba(255, 255, 255, 0.16); border-radius: 8px; }
  .lbclose:hover { color: var(--nx-danger); border-color: var(--nx-danger); }
  .lbimg { flex: 1; min-height: 0; overflow: auto; display: flex; align-items: flex-start; justify-content: center; background: #000; padding: 10px; }
  .lbimg img { border-radius: 6px; display: block; margin: auto; }
  .phbig { color: var(--nx-text-2); font-size: 13px; padding: 40px; }
</style>
