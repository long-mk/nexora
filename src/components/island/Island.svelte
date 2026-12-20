<script lang="ts">
  import { getCurrentWindow } from "@tauri-apps/api/window";
  import { island } from "../../lib/stores/island.svelte";
  import MiniIsland from "./MiniIsland.svelte";
  import ExpandedIsland from "./ExpandedIsland.svelte";

  // Drag the frameless window from the pill background, but never from controls.
  function startDrag(e: PointerEvent) {
    const el = e.target as HTMLElement;
    if (el.closest("button, a, input, .no-drag")) return;
    void getCurrentWindow().startDragging();
  }
</script>

<div
  class="island"
  data-state={island.state}
  onpointerdown={startDrag}
  role="region"
  aria-label="NEXORA Dynamic Island"
>
  {#if island.state === "mini"}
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
    padding: 6px;
  }
</style>
