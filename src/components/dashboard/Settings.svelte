<script lang="ts">
  import AppearanceTab from "./settings/tabs/AppearanceTab.svelte";
  import ModulesTab from "./settings/tabs/ModulesTab.svelte";
  import ShortcutsTab from "./settings/tabs/ShortcutsTab.svelte";
  import StartupTab from "./settings/tabs/StartupTab.svelte";
  import StorageTab from "./settings/tabs/StorageTab.svelte";
  import AboutTab from "./settings/tabs/AboutTab.svelte";

  const tabs = [
    { id: "appearance", label: "Appearance" },
    { id: "modules", label: "Modules" },
    { id: "shortcuts", label: "Shortcuts" },
    { id: "startup", label: "Startup" },
    { id: "storage", label: "Storage & Privacy" },
    { id: "about", label: "About" },
  ] as const;

  let tab = $state<(typeof tabs)[number]["id"]>("appearance");
</script>

<div class="tabs">
  {#each tabs as t (t.id)}
    <button class="t" class:active={tab === t.id} onclick={() => (tab = t.id)}>
      {t.label}
    </button>
  {/each}
</div>

<div class="pane">
  {#if tab === "appearance"}
    <AppearanceTab />
  {:else if tab === "modules"}
    <ModulesTab />
  {:else if tab === "shortcuts"}
    <ShortcutsTab />
  {:else if tab === "startup"}
    <StartupTab />
  {:else if tab === "storage"}
    <StorageTab />
  {:else if tab === "about"}
    <AboutTab />
  {/if}
</div>

<style>
  .tabs {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
    margin-bottom: 18px;
    border-bottom: 1px solid rgba(255, 255, 255, 0.08);
    padding-bottom: 12px;
  }
  .t {
    padding: 7px 14px;
    border-radius: 999px;
    background: transparent;
    border: 1px solid transparent;
    color: var(--nx-text-2);
    font-size: 13px;
  }
  .t:hover {
    color: var(--nx-text);
  }
  .t.active {
    color: var(--nx-text);
    background: color-mix(in srgb, var(--nx-accent) 20%, transparent);
    border-color: color-mix(in srgb, var(--nx-accent) 45%, transparent);
    font-weight: 600;
  }
  .pane {
    display: flex;
    flex-direction: column;
    gap: var(--nx-gap);
    max-width: 720px;
  }
</style>
