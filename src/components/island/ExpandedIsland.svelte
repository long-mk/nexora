<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { fly } from "svelte/transition";
  import { island } from "../../lib/stores/island.svelte";
  import ClockSection from "./sections/ClockSection.svelte";
  import MusicSection from "./sections/MusicSection.svelte";
  import PomodoroSection from "./sections/PomodoroSection.svelte";
  import ShelfSection from "./sections/ShelfSection.svelte";
  import NotificationsSection from "./sections/NotificationsSection.svelte";
  import SystemSection from "./sections/SystemSection.svelte";
  import ClipboardSection from "./sections/ClipboardSection.svelte";
  import ScreenSection from "./sections/ScreenSection.svelte";
  import HardwareSection from "./sections/HardwareSection.svelte";

  let el: HTMLDivElement | undefined = $state();
  let ro: ResizeObserver | undefined;

  const header = $derived(
    new Date(island.now).toLocaleString("vi-VN", {
      weekday: "short",
      day: "numeric",
      month: "short",
      hour: "2-digit",
      minute: "2-digit",
    })
  );
  const headerShort = $derived(
    new Date(island.now).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
  );

  onMount(() => {
    if (el && typeof ResizeObserver !== "undefined") {
      let raf = 0;
      ro = new ResizeObserver(() => {
        // Coalesce bursts (async thumbnail loads) into one resize per frame.
        if (raf) return;
        raf = requestAnimationFrame(() => {
          raf = 0;
          if (el) island.setSize(el.offsetHeight);
        });
      });
      ro.observe(el);
      island.setSize(el.offsetHeight);
    }
  });
  onDestroy(() => {
    ro?.disconnect();
  });

  // Mouse wheel / two-finger trackpad switches sections along the dominant axis.
  function onWheel(e: WheelEvent) {
    const d = Math.abs(e.deltaY) >= Math.abs(e.deltaX) ? e.deltaY : e.deltaX;
    if (d !== 0) {
      e.preventDefault();
      island.onWheel(d);
    }
  }
</script>

<div class="expanded no-drag" class:vertical={island.vertical} bind:this={el}>
  <header class="hd">
    <span class="logo"></span>
    <span class="dt">{island.vertical ? headerShort : header}</span>
    <button class="close" title="Gập vào" onclick={() => island.setTucked(true)}>▣</button>
    <button class="close" title="Thu nhỏ" onclick={() => island.collapse()}>⌄</button>
  </header>

  <div class="card" role="group" aria-label="Island section" onwheel={onWheel}>
    {#key island.active}
      <div class="slide" in:fly={{ x: 28 * island.dir, duration: 200, opacity: 0.55 }}>
        {#if island.active === "music"}
          <MusicSection />
        {:else if island.active === "pomodoro"}
          <PomodoroSection />
        {:else if island.active === "shelf"}
          <ShelfSection />
        {:else if island.active === "notifications"}
          <NotificationsSection />
        {:else if island.active === "system"}
          <SystemSection />
        {:else if island.active === "clipboard"}
          <ClipboardSection />
        {:else if island.active === "screen"}
          <ScreenSection />
        {:else if island.active === "hardware"}
          <HardwareSection />
        {:else}
          <ClockSection />
        {/if}
      </div>
    {/key}
  </div>

  {#if island.available.length > 1}
    <footer class="nav">
      <button class="arw" onclick={() => island.goPrev()} aria-label="Ngăn trước">‹</button>
      <div class="dots">
        {#each island.available as id}
          <button class="dot" class:on={id === island.active} onclick={() => island.select(id)} aria-label={id}></button>
        {/each}
      </div>
      <button class="arw" onclick={() => island.goNext()} aria-label="Ngăn sau">›</button>
    </footer>
  {/if}
</div>

<style>
  .expanded {
    width: 100%;
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 10px 12px;
    background: var(--nx-island);
    border: 1px solid rgba(255, 255, 255, 0.08);
    border-radius: var(--nx-radius-island);
    color: var(--nx-text);
  }
  .hd { display: flex; align-items: center; gap: 6px; }
  .expanded.vertical .hd { flex-wrap: wrap; row-gap: 2px; }
  .logo { width: 9px; height: 9px; border-radius: 50%; background: var(--nx-accent); box-shadow: 0 0 10px var(--nx-accent); }
  .dt { font-size: 11px; color: var(--nx-text-2); text-transform: capitalize; flex: 1; }
  .close { background: transparent; border: none; color: var(--nx-text-2); font-size: 14px; cursor: pointer; padding: 2px 4px; }
  .close:hover { color: var(--nx-text); }
  .card { width: 100%; }
  .slide { width: 100%; }
  .nav { display: flex; align-items: center; justify-content: center; gap: 12px; }
  .arw { background: transparent; border: none; color: var(--nx-text-2); font-size: 18px; cursor: pointer; }
  .arw:hover { color: var(--nx-text); }
  .dots { display: flex; gap: 6px; }
  .dot { width: 7px; height: 7px; padding: 0; border-radius: 50%; border: none; background: rgba(255, 255, 255, 0.22); cursor: pointer; transition: background 0.15s ease, transform 0.15s ease; }
  .dot:hover { transform: scale(1.25); }
  .dot.on { background: var(--nx-accent); }
</style>
