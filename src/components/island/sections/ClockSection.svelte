<script lang="ts">
  import { island } from "../../../lib/stores/island.svelte";

  let time = $derived(
    new Date(island.now).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
  );
  let date = $derived(
    new Date(island.now).toLocaleDateString("vi-VN", {
      weekday: "short",
      day: "numeric",
      month: "short",
    })
  );
</script>

<div class="clock">
  <div class="t">{time}</div>
  <div class="d">{date}</div>
</div>

<style>
  .clock {
    text-align: center;
    padding: 4px 0;
  }
  .t {
    font-size: 34px;
    font-weight: 700;
    font-variant-numeric: tabular-nums;
  }
  .d {
    font-size: 12px;
    color: var(--nx-text-2);
    text-transform: capitalize;
  }
</style>
