<script lang="ts">
  import { onMount } from "svelte";
  import { api } from "../../../../lib/api";
  import type { HotkeyInfo } from "../../../../lib/types";
  import Panel from "../../../shared/Panel.svelte";

  const slots = [
    { key: "island" as const, label: "Bật / tắt Island" },
    { key: "dashboard" as const, label: "Mở Dashboard" },
  ];

  let hk = $state<HotkeyInfo>({ island: "", dashboard: "" });
  let recording = $state<null | "island" | "dashboard">(null);
  let preview = $state("");
  let err = $state("");
  let saved = $state("");

  onMount(async () => {
    try {
      hk = await api.getHotkeys();
    } catch (e) {
      err = "Không đọc được phím tắt: " + String(e);
    }
  });

  // While recording, capture the next modifier+key combo. Escape cancels.
  $effect(() => {
    if (!recording) return;
    const handler = (e: KeyboardEvent) => {
      e.preventDefault();
      if (e.key === "Escape") {
        recording = null;
        preview = "";
        return;
      }
      const combo = buildCombo(e);
      if (combo) preview = combo;
    };
    window.addEventListener("keydown", handler, true);
    return () => window.removeEventListener("keydown", handler, true);
  });

  function buildCombo(e: KeyboardEvent): string {
    const mods: string[] = [];
    if (e.ctrlKey) mods.push("Ctrl");
    if (e.altKey) mods.push("Alt");
    if (e.shiftKey) mods.push("Shift");
    if (e.metaKey) mods.push("Super");
    const key = keyName(e);
    if (!key || mods.length === 0) return ""; // need a key + at least one modifier
    return [...mods, key].join("+");
  }

  function keyName(e: KeyboardEvent): string {
    const c = e.code;
    if (/^Key[A-Z]$/.test(c)) return c.slice(3);
    if (/^Digit[0-9]$/.test(c)) return c.slice(5);
    if (/^F([1-9]|1[0-9]|2[0-4])$/.test(c)) return c;
    if (/^Arrow(Up|Down|Left|Right)$/.test(c)) return c.slice(5);
    const map: Record<string, string> = {
      Space: "Space",
      Enter: "Return",
      NumpadEnter: "Return",
      Tab: "Tab",
      Backspace: "Backspace",
      Delete: "Delete",
      Insert: "Insert",
      Home: "Home",
      End: "End",
      PageUp: "PageUp",
      PageDown: "PageDown",
      Minus: "Minus",
      Equal: "Equal",
      BracketLeft: "BracketLeft",
      BracketRight: "BracketRight",
      Backslash: "Backslash",
      Semicolon: "Semicolon",
      Quote: "Quote",
      Comma: "Comma",
      Period: "Period",
      Slash: "Slash",
      Backquote: "Backquote",
    };
    return map[c] ?? "";
  }

  function startRecord(slot: "island" | "dashboard") {
    recording = slot;
    preview = "";
    err = "";
    saved = "";
  }

  async function save() {
    if (!recording || !preview) return;
    err = "";
    saved = "";
    const slot = recording;
    try {
      hk = await api.setHotkey(slot, preview);
      saved = `Đã đặt: ${hk[slot]}`;
    } catch (e) {
      err = "Không đặt được: " + String(e);
      try {
        hk = await api.getHotkeys();
      } catch {
        /* keep stale */
      }
    } finally {
      recording = null;
      preview = "";
    }
  }
</script>

<Panel title="Global shortcuts">
  <div class="list">
    {#each slots as s (s.key)}
      <div class="row">
        <span class="label">{s.label}</span>
        {#if recording === s.key}
          <div class="rec">
            <span class="kbd">
              {preview || "Nhấn tổ hợp phím…"}
            </span>
            <button class="primary" disabled={!preview} onclick={save}>Lưu</button>
            <button class="ghost" onclick={() => ((recording = null), (preview = ""))}>Huỷ</button>
          </div>
        {:else}
          <div class="show">
            <span class="kbd">{hk[s.key] || "—"}</span>
            <button class="ghost" onclick={() => startRecord(s.key)}>Ghi</button>
          </div>
        {/if}
      </div>
    {/each}
  </div>

  {#if err}<p class="err">{err}</p>{/if}
  {#if saved}<p class="ok">{saved}</p>{/if}

  <p class="note">
    Cần ít nhất một phím điều khiển (Ctrl/Alt/Shift). Nếu tổ hợp đã bị ứng dụng khác chiếm,
    NEXORA báo lỗi và giữ phím cũ — không bao giờ ở trạng thái phím tắt hỏng.
    Đặt lại tất cả ở tab <strong>Storage</strong>.
  </p>
</Panel>

<style>
  .list {
    display: flex;
    flex-direction: column;
    gap: 10px;
  }
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    padding: 10px 12px;
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
  }
  .label {
    font-size: 14px;
    font-weight: 600;
  }
  .show,
  .rec {
    display: flex;
    align-items: center;
    gap: 8px;
  }
  .kbd {
    font-family: ui-monospace, "Segoe UI Mono", monospace;
    font-size: 12px;
    padding: 4px 10px;
    border-radius: 8px;
    background: var(--nx-card);
    border: 1px solid rgba(255, 255, 255, 0.1);
    min-width: 90px;
    text-align: center;
  }
  button {
    padding: 6px 12px;
    border-radius: var(--nx-radius-sm);
    font-size: 12px;
    font-weight: 600;
    border: 1px solid transparent;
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
  .err {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--nx-danger);
  }
  .ok {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--nx-success);
  }
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
</style>
