<script lang="ts">
  import { modules } from "../../lib/stores/modules.svelte";
  import Sidebar from "./Sidebar.svelte";
  import Overview from "./Overview.svelte";
  import Settings from "./Settings.svelte";
  import MetricsPanel from "./MetricsPanel.svelte";
  import QuickSettings from "./panels/QuickSettings.svelte";
  import Clipboard from "./panels/Clipboard.svelte";
  import FileShelf from "./panels/FileShelf.svelte";
  import Music from "./panels/Music.svelte";
  import Notifications from "./panels/Notifications.svelte";
  import Hardware from "./panels/Hardware.svelte";
  import Productivity from "./panels/Productivity.svelte";
  import ScreenTools from "./panels/ScreenTools.svelte";
  import FirstRun from "./FirstRun.svelte";
  import Panel from "../shared/Panel.svelte";
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { EVENTS } from "../../lib/eventBus";

  const NAV_KEY = "nx_dashboard_tab";
  let selected = $state(localStorage.getItem(NAV_KEY) || "overview");
  let unlistenNav: (() => void) | undefined;

  onMount(() => {
    try {
      void listen<{ tab: string }>(EVENTS.dashboardTab, (e) => {
        if (e.payload?.tab) selected = e.payload.tab;
      }).then((u) => (unlistenNav = u));
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => unlistenNav?.());

  const current = $derived(
    modules.modules.find((m) => m.id === selected) ?? null
  );
</script>

<div class="shell">
  <FirstRun />
  <Sidebar {selected} onSelect={(id) => (selected = id)} />

  <main class="content nx-scroll">
    {#if selected === "overview"}
      <h1>Overview</h1>
      <Overview />
    {:else if selected === "settings"}
      <h1>Settings</h1>
      <Settings />
    {:else if current}
      <h1>{current.name}</h1>
      {#if current.id === "system"}
        <MetricsPanel />
      {:else if current.id === "quick-settings"}
        <QuickSettings />
      {:else if current.id === "clipboard"}
        <Clipboard />
      {:else if current.id === "file-shelf"}
        <FileShelf />
      {:else if current.id === "music"}
        <Music />
      {:else if current.id === "notifications"}
        <Notifications />
      {:else if current.id === "hardware-hud"}
        <Hardware />
      {:else if current.id === "productivity"}
        <Productivity />
      {:else if current.id === "screen-tools"}
        <ScreenTools />
      {:else if current.status === "foundation"}
        <Panel title="Status">
          <p>Core is running. See <strong>Overview</strong> for live info.</p>
        </Panel>
      {:else}
        <Panel title="Status">
          <p class="planned">
            <strong>Planned — Phase {current.phase}.</strong><br />
            This module is registered and can be surfaced on the Island, but its real
            functionality is not implemented yet. NEXORA does not ship mockups that
            pretend to work (plan §10).
          </p>
        </Panel>
      {/if}
    {:else}
      <h1>Not found</h1>
    {/if}
  </main>
</div>

<style>
  .shell {
    display: flex;
    height: 100vh;
    width: 100vw;
    background: var(--nx-bg);
    color: var(--nx-text);
  }
  .content {
    flex: 1;
    padding: 28px 32px;
    height: 100%;
  }
  h1 {
    margin: 0 0 18px;
    font-size: 22px;
    font-weight: 700;
  }
  .planned {
    font-size: 14px;
    line-height: 1.6;
    color: var(--nx-text-2);
  }
</style>
