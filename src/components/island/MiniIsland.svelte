<script lang="ts">
  import { island } from "../../lib/stores/island.svelte";

  let clock = $derived(
    new Date(island.now).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
  );
  let act = $derived(island.activity);
  let glyph = $derived(
    act && act.kind !== "idle"
      ? act.kind === "now-playing"
        ? "♪"
        : act.kind === "timer"
        ? "⏱"
        : act.kind === "notification"
        ? "🔔"
        : act.kind === "clipboard"
        ? "📋"
        : "●"
      : ""
  );
</script>

<button
  class="mini"
  class:vertical={island.vertical}
  onclick={() => island.expand()}
  onkeydown={(e) => {
    if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      void island.expand();
    }
  }}
  aria-label="Mở NEXORA Island"
>
  <span class="logo"></span>
  <span class="clock">{clock}</span>
  {#if glyph}<span class="glyph">{glyph}</span>{/if}
</button>

<style>
  .mini {
    width: 100%;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 10px;
    padding: 0 14px;
    background: var(--nx-island);
    color: var(--nx-text);
    border: 1px solid rgba(255, 255, 255, 0.07);
    border-radius: var(--nx-radius-island);
    backdrop-filter: blur(var(--nx-blur));
    cursor: pointer;
    transition: border-color 0.18s ease;
  }
  .mini:hover { border-color: color-mix(in srgb, var(--nx-accent) 60%, transparent); }
  .mini.vertical { flex-direction: column; gap: 6px; padding: 10px 0; }
  .logo { width: 10px; height: 10px; border-radius: 50%; background: var(--nx-accent); box-shadow: 0 0 10px var(--nx-accent); flex-shrink: 0; }
  .clock { font-variant-numeric: tabular-nums; font-weight: 600; letter-spacing: 0.3px; font-size: 14px; }
  .glyph { font-size: 12px; color: var(--nx-text-2); }
</style>
