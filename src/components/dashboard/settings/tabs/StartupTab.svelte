<script lang="ts">
  import { onMount } from "svelte";
  import { enable, disable, isEnabled } from "@tauri-apps/plugin-autostart";
  import { settings } from "../../../../lib/stores/settings.svelte";
  import Panel from "../../../shared/Panel.svelte";

  let auto = $state(false);
  let busy = $state(false);
  let err = $state("");

  onMount(async () => {
    try {
      auto = await isEnabled();
    } catch (e) {
      err = "Không đọc được trạng thái autostart: " + String(e);
    }
  });

  async function toggleAuto(v: boolean) {
    busy = true;
    err = "";
    try {
      if (v) await enable();
      else await disable();
      auto = v;
    } catch (e) {
      err = "Thay đổi autostart thất bại: " + String(e);
      auto = !v; // reflect real state
    } finally {
      busy = false;
    }
  }

  async function toggleMin(v: boolean) {
    err = "";
    try {
      await settings.setFlag("start_minimized", v);
    } catch (e) {
      err = String(e);
    }
  }
</script>

<Panel title="Startup">
  <div class="row">
    <div>
      <div class="name">Khởi động cùng Windows</div>
      <div class="sub">Chạy NEXORA tự động khi đăng nhập.</div>
    </div>
    <label class="switch">
      <input type="checkbox" checked={auto} disabled={busy} onchange={(e) => toggleAuto((e.target as HTMLInputElement).checked)} />
      <span class="slider"></span>
    </label>
  </div>

  <div class="row">
    <div>
      <div class="name">Mở ở chế độ ẩn</div>
      <div class="sub">Ẩn Island khi khởi động (bật từ khay hệ thống).</div>
    </div>
    <label class="switch">
      <input type="checkbox" checked={settings.flags.start_minimized} onchange={(e) => toggleMin((e.target as HTMLInputElement).checked)} />
      <span class="slider"></span>
    </label>
  </div>

  <div class="row disabled">
    <div>
      <div class="name">Tự ẩn khi toàn màn hình</div>
      <div class="sub">Sẽ bật ở Phase 2 (cần phát hiện fullscreen thật).</div>
    </div>
    <label class="switch">
      <input type="checkbox" checked={settings.flags.hide_on_fullscreen} disabled />
      <span class="slider"></span>
    </label>
  </div>

  {#if err}<p class="err">{err}</p>{/if}
  {#if busy}<p class="sub">Đang lưu…</p>{/if}
</Panel>

<style>
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    padding: 12px 0;
    border-bottom: 1px solid rgba(255, 255, 255, 0.05);
  }
  .row:last-child {
    border-bottom: none;
  }
  .row.disabled {
    opacity: 0.55;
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
  .err {
    margin: 12px 0 0;
    font-size: 12px;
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
  input:disabled + .slider {
    opacity: 0.4;
  }
</style>
