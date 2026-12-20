<script lang="ts">
  import { modules } from "../../lib/stores/modules.svelte";
</script>

<div class="mods">
  {#each modules.modules as m (m.id)}
    <div class="mod">
      <div class="mod-main">
        <span class="name">{m.name}</span>
        <span class="phase">Phase {m.phase}</span>
        {#if m.status === "planned"}<span class="soon">soon</span>{/if}
      </div>
      <label class="switch" title={m.id === "core" || m.id === "settings" ? "Luôn bật (Core)" : ""}>
        <input
          type="checkbox"
          checked={m.enabled}
          disabled={m.id === "core" || m.id === "settings"}
          onchange={(e) => modules.toggle(m.id, (e.target as HTMLInputElement).checked)}
        />
        <span class="slider"></span>
      </label>
    </div>
  {/each}
</div>

<style>
  .mods {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .mod {
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 10px 12px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-bg-2);
  }
  .mod-main {
    display: flex;
    align-items: center;
    gap: 10px;
  }
  .name {
    font-size: 14px;
    font-weight: 600;
  }
  .phase {
    font-size: 11px;
    color: var(--nx-text-2);
  }
  .soon {
    font-size: 10px;
    color: var(--nx-warning);
    border: 1px solid color-mix(in srgb, var(--nx-warning) 40%, transparent);
    padding: 1px 6px;
    border-radius: 999px;
  }
  .switch {
    position: relative;
    display: inline-block;
    width: 40px;
    height: 22px;
    flex-shrink: 0;
  }
  .switch input {
    opacity: 0;
    width: 0;
    height: 0;
  }
  .slider {
    position: absolute;
    inset: 0;
    background: #3a3c45;
    border-radius: 999px;
    transition: background 0.2s ease;
  }
  .slider::before {
    content: "";
    position: absolute;
    height: 16px;
    width: 16px;
    left: 3px;
    top: 3px;
    background: #fff;
    border-radius: 50%;
    transition: transform 0.2s ease;
  }
  input:checked + .slider {
    background: var(--nx-accent);
  }
  input:checked + .slider::before {
    transform: translateX(18px);
  }
  input:disabled + .slider {
    opacity: 0.4;
  }
</style>
