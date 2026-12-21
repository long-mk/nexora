<script lang="ts">
  import { island } from "../../lib/stores/island.svelte";
  import MiniIsland from "./MiniIsland.svelte";
  import ExpandedIsland from "./ExpandedIsland.svelte";

  // Drag-to-move is handled inside MiniIsland (manual window move + edge snap), so this
  // wrapper does NOT call native startDragging (which would swallow the pill's pointer events).
</script>

<div class="island" role="presentation" data-edge={island.edge} data-state={island.tucked ? "tucked" : island.state}>
  {#if island.tucked}
    <button class="nub" onclick={() => { island.setTucked(false); void island.expand(); }} title="Mở NEXORA" aria-label="Mở NEXORA">
      <span class="ndot"></span>
    </button>
  {:else if island.state === "mini"}
    <MiniIsland />
  {:else}
    <ExpandedIsland />
  {/if}
</div>

<style>
  .island {
    width: 100%;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 4px;
  }
  .nub {
    width: 100%;
    height: 100%;
    border-radius: 999px;
    background: color-mix(in srgb, var(--nx-island) 82%, transparent);
    border: 1px solid color-mix(in srgb, var(--nx-accent) 40%, transparent);
    display: flex;
    align-items: center;
    justify-content: center;
    cursor: pointer;
    backdrop-filter: blur(var(--nx-blur));
  }
  .ndot {
    width: 22px;
    height: 4px;
    border-radius: 999px;
    background: var(--nx-accent);
    box-shadow: 0 0 10px var(--nx-accent);
    transition: transform 0.15s ease;
  }
  .island[data-edge="left"] .ndot,
  .island[data-edge="right"] .ndot { width: 4px; height: 22px; }
  .nub:hover .ndot { transform: scale(1.25); }
</style>
