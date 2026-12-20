<script lang="ts">
  import { onMount } from "svelte";
  import { api } from "../../../../lib/api";
  import { settings } from "../../../../lib/stores/settings.svelte";
  import { modules } from "../../../../lib/stores/modules.svelte";
  import type { DataInfo } from "../../../../lib/types";
  import Panel from "../../../shared/Panel.svelte";

  let data = $state<DataInfo | null>(null);
  let confirm: "none" | "reset" | "clear" = $state("none");
  let msg = $state("");
  let busy = $state(false);

  async function reload() {
    try {
      data = await api.dataInfo();
    } catch {
      data = null;
    }
  }
  onMount(reload);

  function fmtSize(b: number): string {
    if (b < 1024) return `${b} B`;
    if (b < 1024 * 1024) return `${(b / 1024).toFixed(1)} KB`;
    return `${(b / 1024 / 1024).toFixed(2)} MB`;
  }

  async function doReset() {
    busy = true;
    msg = "";
    try {
      await api.resetSettings();
      await settings.reload();
      await modules.load();
      msg = "Đã khôi phục giá trị mặc định.";
    } catch (e) {
      msg = "Lỗi: " + String(e);
    } finally {
      busy = false;
      confirm = "none";
      await reload();
    }
  }

  async function doClear() {
    busy = true;
    msg = "";
    try {
      const r = await api.clearData();
      await settings.reload();
      await modules.load();
      msg = r.message;
    } catch (e) {
      msg = "Lỗi: " + String(e);
    } finally {
      busy = false;
      confirm = "none";
      await reload();
    }
  }
</script>

<Panel title="Storage">
  {#if data}
    <dl class="kv">
      <div><dt>Dữ liệu</dt><dd>{fmtSize(data.size_bytes)}</dd></div>
      <div><dt>Vị trí DB</dt><dd class="path" title={data.db_path}>{data.db_path}</dd></div>
    </dl>
    <p class="note">
      Toàn bộ dữ liệu nằm cục bộ trên máy bạn (local-first). Chưa bật thu thập clipboard /
      notification / screenshot — các mục này sẽ có ở đúng phase.
    </p>
  {:else}
    <p class="note">Không đọc được thông tin lưu trữ.</p>
  {/if}
</Panel>

<Panel title="Reset & Clear">
  <div class="actions">
    <button class="ghost" disabled={busy} onclick={() => (confirm = "reset")}>Khôi phục mặc định</button>
    <button class="danger" disabled={busy} onclick={() => (confirm = "clear")}>Xoá toàn bộ dữ liệu</button>
  </div>

  {#if confirm !== "none"}
    <div class="confirm">
      <p>
        {confirm === "reset"
          ? "Đặt lại theme, accent, kích thước Island, phím tắt và trạng thái module về mặc định?"
          : "Xoá TOÀN BỘ dữ liệu NEXORA (cài đặt + module) và khôi phục mặc định? Không thể hoàn tác."}
      </p>
      <div class="actions">
        <button
          class={confirm === "clear" ? "danger" : "primary"}
          disabled={busy}
          onclick={() => (confirm === "reset" ? doReset() : doClear())}
        >
          Xác nhận
        </button>
        <button class="ghost" disabled={busy} onclick={() => (confirm = "none")}>Huỷ</button>
      </div>
    </div>
  {/if}

  {#if msg}<p class="msg">{msg}</p>{/if}
</Panel>

<style>
  .kv {
    display: flex;
    flex-direction: column;
    gap: 10px;
    margin: 0;
  }
  .kv > div {
    display: flex;
    justify-content: space-between;
    gap: 16px;
    align-items: baseline;
  }
  dt {
    color: var(--nx-text-2);
    font-size: 13px;
  }
  dd {
    margin: 0;
    font-weight: 600;
    font-size: 14px;
  }
  .path {
    font-size: 12px;
    font-weight: 500;
    max-width: 320px;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    direction: rtl;
    text-align: right;
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
  .actions {
    display: flex;
    gap: 10px;
  }
  button {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    font-size: 13px;
    font-weight: 600;
    border: 1px solid transparent;
  }
  button:disabled {
    opacity: 0.6;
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
  .danger {
    background: color-mix(in srgb, var(--nx-danger) 18%, transparent);
    color: var(--nx-danger);
    border-color: color-mix(in srgb, var(--nx-danger) 50%, transparent);
  }
  .confirm {
    margin-top: 14px;
    padding: 14px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
  }
  .confirm p {
    margin: 0 0 12px;
    font-size: 13px;
    line-height: 1.5;
  }
  .msg {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--nx-success);
  }
</style>
