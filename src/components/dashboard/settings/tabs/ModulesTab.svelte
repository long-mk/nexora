<script lang="ts">
  import Panel from "../../../shared/Panel.svelte";
  import ModuleList from "../../ModuleList.svelte";
</script>

<Panel title="Modules">
  <ModuleList />
  <p class="note">
    Bật module để nó xuất hiện trên Island. "soon" = module đã đăng ký nhưng tính năng
    thật sẽ ship ở đúng phase của nó (plan §10 — không có mockup giả hoạt động).
  </p>
</Panel>

<style>
  .note {
    margin: 14px 0 0;
    font-size: 12px;
    line-height: 1.5;
    color: var(--nx-text-2);
  }
</style>
