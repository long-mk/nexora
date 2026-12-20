<script lang="ts">
  import type { Snippet } from "svelte";

  let { title, children }: { title: string; children: Snippet } = $props();
</script>

<section class="panel">
  <header class="head">{title}</header>
  <div class="body">{@render children()}</div>
</section>

<style>
  .panel {
    background: var(--nx-card);
    border: 1px solid rgba(255, 255, 255, 0.06);
    border-radius: var(--nx-radius-card);
    overflow: hidden;
  }
  .head {
    padding: 12px 16px;
    font-size: 12px;
    text-transform: uppercase;
    letter-spacing: 1.5px;
    color: var(--nx-text-2);
    border-bottom: 1px solid rgba(255, 255, 255, 0.06);
  }
  .body {
    padding: 16px;
  }
</style>
