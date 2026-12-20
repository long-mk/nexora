<script lang="ts">
  import { onMount } from "svelte";
  import { clipboard as store } from "../../../lib/stores/clipboard.svelte";

  let { id }: { id: number } = $props();
  let canvas: HTMLCanvasElement | undefined = $state();
  let loading = $state(true);

  onMount(async () => {
    try {
      const d = await store.imageData(id);
      if (!d || !canvas) return;
      const bin = atob(d.base64);
      const bytes = new Uint8ClampedArray(bin.length);
      for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      const img = new ImageData(bytes, d.width, d.height);
      canvas.width = d.width;
      canvas.height = d.height;
      canvas.getContext("2d")?.putImageData(img, 0, 0);
    } finally {
      loading = false;
    }
  });
</script>

{#if loading}
  <span class="ph">ảnh…</span>
{:else}
  <canvas bind:this={canvas} class="thumb" title="Clipboard image"></canvas>
{/if}

<style>
  .thumb {
    max-width: 140px;
    max-height: 90px;
    border-radius: 8px;
    background: var(--nx-bg-2);
    object-fit: contain;
  }
  .ph {
    font-size: 12px;
    color: var(--nx-text-2);
  }
</style>
