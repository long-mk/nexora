<script lang="ts">
  import { modules } from "../../lib/stores/modules.svelte";

  let { selected, onSelect }: { selected: string; onSelect: (id: string) => void } = $props();

  const nav = $derived([
    { id: "overview", name: "Overview" },
    ...modules.modules
      .filter((m) => m.id !== "core" && m.id !== "settings")
      .map((m) => ({ id: m.id, name: m.name })),
    { id: "settings", name: "Settings" },
  ]);
</script>

<aside class="sidebar">
  <div class="brand">
    <span class="dot"></span>
    <strong>NEXORA</strong>
  </div>
  <nav>
    {#each nav as item (item.id)}
      <button
        class="item"
        class:active={selected === item.id}
        onclick={() => onSelect(item.id)}
      >
        {item.name}
      </button>
    {/each}
  </nav>
</aside>

<style>
  .sidebar {
    width: 220px;
    flex-shrink: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
    padding: 18px 12px;
    background: var(--nx-bg-2);
    border-right: 1px solid rgba(255, 255, 255, 0.06);
    height: 100%;
  }
  .brand {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 6px 10px 16px;
    letter-spacing: 1.5px;
    font-size: 13px;
  }
  .dot {
    width: 10px;
    height: 10px;
    border-radius: 50%;
    background: var(--nx-accent);
    box-shadow: 0 0 12px var(--nx-accent);
  }
  nav {
    display: flex;
    flex-direction: column;
    gap: 2px;
    overflow-y: auto;
  }
  .item {
    text-align: left;
    padding: 9px 12px;
    border-radius: var(--nx-radius-sm);
    background: transparent;
    border: none;
    color: var(--nx-text-2);
    font-size: 13px;
    transition: background 0.15s ease, color 0.15s ease;
  }
  .item:hover {
    color: var(--nx-text);
    background: color-mix(in srgb, var(--nx-accent) 12%, transparent);
  }
  .item.active {
    color: var(--nx-text);
    background: color-mix(in srgb, var(--nx-accent) 22%, transparent);
    font-weight: 600;
  }
</style>
