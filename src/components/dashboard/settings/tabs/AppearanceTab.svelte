<script lang="ts">
  import { settings } from "../../../../lib/stores/settings.svelte";
  import { island } from "../../../../lib/stores/island.svelte";
  import type { IslandSize } from "../../../../lib/types";
  import Panel from "../../../shared/Panel.svelte";

  const sizes: IslandSize[] = ["small", "medium", "large"];
  const edges = [
    { id: "top", label: "Trên" },
    { id: "bottom", label: "Dưới" },
    { id: "left", label: "Trái" },
    { id: "right", label: "Phải" },
  ] as const;
  const accents = ["#8B7CFF", "#579BFF", "#45D483", "#FFB547", "#FF5F67"];

  async function pickSize(s: IslandSize) {
    await settings.setIslandSize(s);
    await island.applySize();
  }
  async function pickEdge(e: (typeof edges)[number]["id"]) {
    await island.setEdge(e);
  }
</script>

<Panel title="Theme">
  <div class="row">
    <span>Chế độ</span>
    <div class="seg">
      <button class:active={settings.settings.theme === "dark"} onclick={() => settings.setTheme("dark")}>Tối</button>
      <button class:active={settings.settings.theme === "light"} onclick={() => settings.setTheme("light")}>Sáng</button>
    </div>
  </div>
</Panel>

<Panel title="Accent color">
  <div class="swatches">
    {#each accents as c}
      <button
        class="sw"
        class:active={settings.settings.accent.toLowerCase() === c.toLowerCase()}
        style="background:{c}"
        aria-label={`Accent ${c}`}
        onclick={() => settings.setAccent(c)}
      ></button>
    {/each}
    <input
      type="color"
      value={settings.settings.accent}
      aria-label="Tuỳ chỉnh màu"
      onchange={(e) => settings.setAccent((e.target as HTMLInputElement).value)}
    />
  </div>
</Panel>

<Panel title="Island size">
  <div class="seg">
    {#each sizes as s}
      <button class:active={settings.settings.island_size === s} onclick={() => pickSize(s)}>
        {s === "small" ? "Nhỏ" : s === "medium" ? "Vừa" : "Lớn"}
      </button>
    {/each}
  </div>
  <p class="note">Áp dụng ngay cho cửa sổ Island (mini & expanded).</p>
</Panel>

<Panel title="Island position">
  <div class="seg">
    {#each edges as e}
      <button class:active={settings.settings.island_edge === e.id} onclick={() => pickEdge(e.id)}>
        {e.label}
      </button>
    {/each}
  </div>
  <p class="note">Trên/Dưới = ngang · Trái/Phải = dọc. Có thể kéo thả Island tới cạnh, hoặc chọn ở đây.</p>
</Panel>

<style>
  .row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    font-size: 14px;
  }
  .seg {
    display: inline-flex;
    border: 1px solid rgba(255, 255, 255, 0.12);
    border-radius: var(--nx-radius-sm);
    overflow: hidden;
  }
  .seg button {
    padding: 7px 14px;
    background: transparent;
    border: none;
    color: var(--nx-text-2);
    font-size: 13px;
  }
  .seg button.active {
    background: var(--nx-accent);
    color: #0a0a0c;
    font-weight: 600;
  }
  .swatches {
    display: flex;
    align-items: center;
    gap: 10px;
    flex-wrap: wrap;
  }
  .sw {
    width: 28px;
    height: 28px;
    border-radius: 50%;
    border: 2px solid transparent;
  }
  .sw.active {
    border-color: var(--nx-text);
  }
  input[type="color"] {
    width: 40px;
    height: 28px;
    border: none;
    background: transparent;
    cursor: pointer;
  }
  .note {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--nx-text-2);
  }
</style>
