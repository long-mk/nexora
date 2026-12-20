<script lang="ts">
  import { onMount } from "svelte";
  import { quickSettings as qs } from "../../../lib/stores/quicksettings.svelte";
  import Panel from "../../shared/Panel.svelte";

  let draft = $state(0);
  onMount(async () => {
    await qs.load();
    draft = qs.volume.level;
  });

  // Live preview while dragging; commit to the OS on release (change).
  function onInput(e: Event) {
    draft = Number((e.target as HTMLInputElement).value);
  }
  function commit() {
    void qs.setVolume(draft);
  }

  function open(page: string) {
    void qs.openSettings(page);
  }
</script>

<Panel title="Volume">
  {#if qs.volume.available}
    <div class="vol">
      <button
        class="mute"
        class:muted={qs.volume.muted}
        onclick={() => qs.toggleMute()}
        title={qs.volume.muted ? "Bật tiếng" : "Tắt tiếng"}
        aria-label="Toggle mute"
      >
        {qs.volume.muted ? "🔇" : "🔊"}
      </button>
      <input
        type="range"
        min="0"
        max="100"
        value={draft}
        disabled={qs.busy}
        oninput={onInput}
        onchange={commit}
      />
      <span class="pct">{qs.volume.muted ? "muted" : `${qs.volume.level}%`}</span>
    </div>
    <p class="note">Điều khiển master volume thật (WASAPI). Giá trị được OS đọc lại để xác nhận.</p>
  {:else}
    <p class="note warn">
      Không đọc được âm lượng từ OS{qs.volume.error ? `: ${qs.volume.error}` : ""}.
    </p>
    <button class="fallback" onclick={() => open("sound")}>Mở Sound settings</button>
  {/if}
</Panel>

<Panel title="Audio devices">
  {#if qs.devices}
    <div class="dev">
      <span>Output: <strong>{qs.devices.has_output ? "có thiết bị mặc định" : "không có"}</strong></span>
      <span>Input: <strong>{qs.devices.has_input ? "có thiết bị mặc định" : "không có"}</strong></span>
    </div>
    <p class="note">
      Đổi thiết bị mặc định không được hỗ trợ an toàn bằng API công khai → mở Settings để chọn.
    </p>
  {:else}
    <p class="note">Không đọc được danh sách thiết bị.</p>
  {/if}
  <button class="fallback" onclick={() => open("sound")}>Mở Sound settings</button>
</Panel>

<Panel title="Brightness & Night light">
  <p class="note">
    Độ sáng và Night light phụ thuộc driver/phiên bản Windows, API lập trình không đáng tin
    trên mọi máy → NEXORA đưa bạn tới đúng trang Settings thay vì giả điều khiển.
  </p>
  <div class="btns">
    <button class="fallback" onclick={() => open("display")}>Độ sáng → Display settings</button>
    <button class="fallback" onclick={() => open("nightlight")}>Night light → Display settings</button>
  </div>
</Panel>

{#if qs.notice}<p class="ok">{qs.notice}</p>{/if}
{#if qs.error}<p class="err">{qs.error}</p>{/if}

<style>
  .vol {
    display: flex;
    align-items: center;
    gap: 14px;
  }
  .mute {
    background: var(--nx-bg-2);
    border: 1px solid rgba(255, 255, 255, 0.08);
    border-radius: var(--nx-radius-sm);
    width: 40px;
    height: 40px;
    font-size: 18px;
  }
  .mute.muted {
    border-color: color-mix(in srgb, var(--nx-danger) 55%, transparent);
  }
  input[type="range"] {
    flex: 1;
    accent-color: var(--nx-accent);
    height: 6px;
  }
  .pct {
    min-width: 56px;
    text-align: right;
    font-variant-numeric: tabular-nums;
    font-weight: 600;
    font-size: 14px;
  }
  .dev {
    display: flex;
    flex-direction: column;
    gap: 8px;
    font-size: 14px;
  }
  .dev strong {
    color: var(--nx-text);
  }
  .note {
    margin: 12px 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
  .warn {
    color: var(--nx-warning);
  }
  .fallback,
  .btns .fallback {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
    border: 1px solid rgba(255, 255, 255, 0.12);
    color: var(--nx-text);
    font-size: 13px;
    font-weight: 600;
  }
  .fallback:hover {
    border-color: var(--nx-accent);
  }
  .btns {
    display: flex;
    gap: 10px;
    flex-wrap: wrap;
  }
  .ok {
    margin: 4px 0 0;
    font-size: 12px;
    color: var(--nx-success);
  }
  .err {
    margin: 4px 0 0;
    font-size: 12px;
    color: var(--nx-danger);
  }
</style>
