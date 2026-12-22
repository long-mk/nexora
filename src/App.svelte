<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { getCurrentWindow } from "@tauri-apps/api/window";
  import { listen } from "@tauri-apps/api/event";
  import { settings } from "./lib/stores/settings.svelte";
  import { modules } from "./lib/stores/modules.svelte";
  import { island } from "./lib/stores/island.svelte";
  import { metrics } from "./lib/stores/metrics.svelte";
  import { screentools } from "./lib/stores/screentools.svelte";
  import { EVENTS, type SystemTickPayload, type SystemMetricsPayload } from "./lib/eventBus";
  import Island from "./components/island/Island.svelte";
  import Dashboard from "./components/dashboard/Dashboard.svelte";

  let view = $state<"island" | "dashboard">("island");
  let ready = $state(false);
  let unlisten: (() => void) | undefined;
  let unlistenMetrics: (() => void) | undefined;
  let unlistenSettings: (() => void) | undefined;
  let unlistenModules: (() => void) | undefined;
  let unlistenShot: (() => void) | undefined;

  onMount(async () => {
    try {
      const label = getCurrentWindow().label;
      view = label.includes("dashboard") ? "dashboard" : "island";
    } catch {
      view = "island";
    }

    // Load each source independently so one failure can never blank the whole window
    // (a rejected Promise.all previously left `ready` false → blank dashboard).
    try { await settings.load(); } catch (e) { console.error("[NEXORA] settings load", e); }
    try { await modules.load(); } catch (e) { console.error("[NEXORA] modules load", e); }
    try { await metrics.init(); } catch (e) { console.error("[NEXORA] metrics init", e); }
    ready = true;
    // Match the window to the persisted island size (backend opens a fixed default).
    if (view === "island") {
      try {
        await island.applySize();
        await island.refreshActivity();
      } catch (e) {
        console.error("[NEXORA] island init", e);
      }
    }

    try {
      unlisten = await listen<SystemTickPayload>(EVENTS.systemTick, (e) => {
        island.setNow(e.payload.nowUnixMs);
        if (view === "island") {
          void island.refreshActivity();
          if (island.state === "expanded") void island.refreshSection();
        }
      });
      unlistenMetrics = await listen<SystemMetricsPayload>(EVENTS.systemMetrics, (e) => {
        metrics.set(e.payload);
      });
      // Cross-window sync: the Island and Dashboard are separate webviews with their own
      // stores, so when one window changes a setting we must reload + re-apply in the other.
      unlistenSettings = await listen(EVENTS.settingsChanged, async () => {
        await settings.reload();
        if (view === "island") {
          await island.applySize();
          await island.refreshSection();
        }
      });
      unlistenModules = await listen(EVENTS.modulesChanged, async () => {
        await modules.load();
        if (view === "island") await island.refreshSection();
      });
      unlistenShot = await listen(EVENTS.screenshotAdded, () => {
        void screentools.load();
      });
    } catch {
      /* non-Tauri preview: clock falls back to local time, metrics stay cached-only */
    }
  });

  onDestroy(() => {
    unlisten?.();
    unlistenMetrics?.();
    unlistenSettings?.();
    unlistenModules?.();
    unlistenShot?.();
  });
</script>

{#if ready}
  {#if view === "dashboard"}
    <Dashboard />
  {:else}
    <Island />
  {/if}
{:else}
  <div class="boot">
    <span class="pulse"></span>
    <span>NEXORA</span>
  </div>
{/if}

<style>
  .boot {
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 10px;
    color: var(--nx-text-2);
    letter-spacing: 3px;
    font-size: 13px;
  }
  .pulse {
    width: 10px;
    height: 10px;
    border-radius: 50%;
    background: var(--nx-accent);
    animation: pulse 1.2s ease-in-out infinite;
  }
  @keyframes pulse {
    0%,
    100% {
      opacity: 0.3;
      transform: scale(0.8);
    }
    50% {
      opacity: 1;
      transform: scale(1.2);
    }
  }
</style>
