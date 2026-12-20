<script lang="ts">
  import { settings } from "../../lib/stores/settings.svelte";
  import { modules } from "../../lib/stores/modules.svelte";

  let done = $derived(settings.flags.first_run_done);

  async function finish() {
    await settings.setFlag("first_run_done", true);
  }

  const tips = [
    { icon: "⌘", title: "Dynamic Island", body: "Pill nổi ở mép trên. Click để mở rộng; Ctrl+Alt+I để ẩn/hiện." },
    { icon: "📊", title: "System", body: "Metrics thật (CPU/RAM/Disk/Network/Pin) — không bịa số." },
    { icon: "🎚", title: "Quick Settings", body: "Điều chỉnh âm lượng thật, mở Settings cho brightness/Night light." },
    { icon: "📋", title: "Clipboard & Shelf", body: "Lịch sử clipboard (mặc định tắt, bật khi cần) + khay kéo-thả tệp." },
  ];
</script>

{#if !done}
  <div class="scrim">
    <div class="modal">
      <header>
        <span class="dot"></span>
        <h2>Chào mừng đến NEXORA</h2>
      </header>
      <p class="lead">
        Người bạn đồng hành desktop hợp nhất: một Island động, các panel nhanh và Dashboard —
        dùng chung một nền tảng, ưu tiên cục bộ (local-first) và mã nguồn mở.
      </p>

      <div class="grid">
        {#each tips as t (t.title)}
          <div class="tip">
            <span class="ic">{t.icon}</span>
            <div>
              <div class="tt">{t.title}</div>
              <div class="tb">{t.body}</div>
            </div>
          </div>
        {/each}
      </div>

      <div class="quick">
        <span class="qh">Bật nhanh module:</span>
        {#each ["system", "quick-settings", "clipboard", "file-shelf"] as id (id)}
          {@const m = modules.modules.find((x) => x.id === id)}
          {#if m}
            <label class="qchip">
              <input type="checkbox" checked={m.enabled} onchange={(e) => modules.toggle(id, (e.target as HTMLInputElement).checked)} />
              {m.name}
            </label>
          {/if}
        {/each}
      </div>

      <button class="go" onclick={finish}>Bắt đầu dùng NEXORA</button>
      <p class="foot">Bạn có thể bật lại hướng dẫn này bằng cách xoá dữ liệu ở Settings → Storage.</p>
    </div>
  </div>
{/if}

<style>
  .scrim {
    position: fixed;
    inset: 0;
    background: rgba(0, 0, 0, 0.55);
    backdrop-filter: blur(4px);
    display: flex;
    align-items: center;
    justify-content: center;
    z-index: 50;
    padding: 24px;
  }
  .modal {
    width: min(560px, 100%);
    background: var(--nx-bg-2);
    border: 1px solid rgba(255, 255, 255, 0.1);
    border-radius: var(--nx-radius-card);
    padding: 26px 28px;
    color: var(--nx-text);
    max-height: 90vh;
    overflow-y: auto;
  }
  header {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-bottom: 8px;
  }
  .dot {
    width: 12px;
    height: 12px;
    border-radius: 50%;
    background: var(--nx-accent);
    box-shadow: 0 0 14px var(--nx-accent);
  }
  h2 {
    margin: 0;
    font-size: 20px;
  }
  .lead {
    font-size: 13px;
    line-height: 1.6;
    color: var(--nx-text-2);
    margin: 6px 0 18px;
  }
  .grid {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 12px;
    margin-bottom: 16px;
  }
  .tip {
    display: flex;
    gap: 10px;
    padding: 12px;
    background: var(--nx-card);
    border-radius: var(--nx-radius-sm);
  }
  .ic {
    font-size: 18px;
  }
  .tt {
    font-size: 13px;
    font-weight: 700;
  }
  .tb {
    font-size: 12px;
    color: var(--nx-text-2);
    line-height: 1.5;
    margin-top: 2px;
  }
  .quick {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 8px;
    margin-bottom: 20px;
  }
  .qh {
    font-size: 12px;
    color: var(--nx-text-2);
  }
  .qchip {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    font-size: 12px;
    padding: 5px 10px;
    border-radius: 999px;
    background: var(--nx-card);
    border: 1px solid rgba(255, 255, 255, 0.08);
    cursor: pointer;
  }
  .go {
    width: 100%;
    padding: 12px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-accent);
    color: #0a0a0c;
    font-weight: 700;
    font-size: 14px;
    border: none;
  }
  .go:hover {
    filter: brightness(1.08);
  }
  .foot {
    margin: 12px 0 0;
    font-size: 11px;
    color: var(--nx-text-2);
    text-align: center;
  }
</style>
