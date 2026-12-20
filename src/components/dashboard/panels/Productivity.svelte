<script lang="ts">
  import { onMount, onDestroy } from "svelte";
  import { listen } from "@tauri-apps/api/event";
  import { productivity as prod } from "../../../lib/stores/productivity.svelte";
  import { EVENTS } from "../../../lib/eventBus";
  import Panel from "../../shared/Panel.svelte";

  const tabs = [
    { id: "timer", label: "Timer" },
    { id: "pomodoro", label: "Pomodoro" },
    { id: "notes", label: "Notes" },
    { id: "tasks", label: "Tasks" },
    { id: "reminders", label: "Reminders" },
  ] as const;
  let tab = $state<(typeof tabs)[number]["id"]>("timer");

  let unlisten: (() => void) | undefined;
  let timer: ReturnType<typeof setInterval> | undefined;

  // local inputs
  let tMinutes = $state(5);
  let tLabel = $state("");
  let workMin = $state(25);
  let breakMin = $state(5);
  let noteDraft = $state("");
  let editingNote = $state<number | null>(null);
  let editDraft = $state("");
  let taskDraft = $state("");
  let remDraft = $state("");
  let remWhen = $state("");

  const st = $derived(prod.state);

  function fmt(ms: number): string {
    const s = Math.max(0, Math.floor(ms / 1000));
    const m = Math.floor(s / 60);
    return `${m}:${(s % 60).toString().padStart(2, "0")}`;
  }

  onMount(async () => {
    await prod.loadAll();
    timer = setInterval(() => {
      if (prod.state?.timer.running || prod.state?.pomodoro.running) void prod.loadState();
    }, 1000);
    try {
      unlisten = await listen(EVENTS.prodState, () => prod.loadState());
    } catch {
      /* ignore */
    }
  });
  onDestroy(() => {
    clearInterval(timer);
    unlisten?.();
  });

  async function submitNote() {
    if (!noteDraft.trim()) return;
    await prod.addNote(noteDraft.trim());
    noteDraft = "";
  }
  async function saveEdit(id: number) {
    await prod.updateNote(id, editDraft);
    editingNote = null;
  }
  async function submitTask() {
    if (!taskDraft.trim()) return;
    await prod.addTask(taskDraft.trim());
    taskDraft = "";
  }
  async function submitReminder() {
    if (!remDraft.trim() || !remWhen) return;
    const ms = new Date(remWhen).getTime();
    if (isNaN(ms)) return;
    await prod.addReminder(remDraft.trim(), ms);
    remDraft = "";
    remWhen = "";
  }
</script>

<div class="tabs">
  {#each tabs as t (t.id)}
    <button class="t" class:active={tab === t.id} onclick={() => (tab = t.id)}>{t.label}</button>
  {/each}
</div>

{#if tab === "timer"}
  <Panel title="Countdown timer">
    {#if st && st.timer.running}
      <div class="big">{fmt(st.timer.remaining_ms)}</div>
      <div class="lbl">{st.timer.label}</div>
      <div class="btns">
        <button class="ghost" onclick={() => prod.timerPause()}>Tạm dừng</button>
        <button class="danger" onclick={() => prod.timerStop()}>Dừng</button>
      </div>
    {:else if st && st.timer.remaining_ms > 0 && !st.timer.running}
      <div class="big">{fmt(st.timer.remaining_ms)}</div>
      <div class="btns">
        <button class="primary" onclick={() => prod.timerResume()}>Tiếp tục</button>
        <button class="danger" onclick={() => prod.timerStop()}>Dừng</button>
      </div>
    {:else}
      <div class="form">
        <div class="quick">
          {#each [1, 3, 5, 10, 25] as q}
            <button class="chip" class:on={tMinutes === q} onclick={() => (tMinutes = q)}>{q}m</button>
          {/each}
        </div>
        <input class="inp" type="number" min="1" bind:value={tMinutes} placeholder="phút" />
        <input class="inp" type="text" bind:value={tLabel} placeholder="Nhãn (vd: pasta)" />
        <button class="primary" onclick={() => prod.timerStart(tMinutes * 60, tLabel)}>Bắt đầu</button>
      </div>
    {/if}
  </Panel>
{:else if tab === "pomodoro"}
  <Panel title="Pomodoro">
    {#if st}
      <div class="phase {st.pomodoro.phase}">{st.pomodoro.phase === "work" ? "Làm việc" : "Nghỉ"}</div>
      <div class="big">{fmt(st.pomodoro.remaining_ms)}</div>
      <div class="lbl">Hoàn thành: {st.pomodoro.completed} hiệp</div>
      <div class="btns">
        {#if st.pomodoro.running}
          <button class="ghost" onclick={() => prod.pomoPause()}>Tạm dừng</button>
        {:else}
          <button class="primary" onclick={() => prod.pomoStart()}>Bắt đầu</button>
        {/if}
        <button class="danger" onclick={() => prod.pomoReset()}>Reset</button>
      </div>
      <div class="durs">
        <label>Làm việc (phút) <input class="inp sm" type="number" min="1" bind:value={workMin} onchange={() => prod.pomoSet(workMin, breakMin)} /></label>
        <label>Nghỉ (phút) <input class="inp sm" type="number" min="1" bind:value={breakMin} onchange={() => prod.pomoSet(workMin, breakMin)} /></label>
      </div>
    {/if}
  </Panel>
{:else if tab === "notes"}
  <Panel title="Notes">
    <div class="row2">
      <textarea class="area" rows="2" placeholder="Ghi chú…" bind:value={noteDraft}></textarea>
      <button class="primary" onclick={submitNote}>Thêm</button>
    </div>
    {#if prod.notes.length === 0}
      <p class="note">Chưa có ghi chú.</p>
    {:else}
      <ul class="list">
        {#each prod.notes as n (n.id)}
          <li class="item">
            {#if editingNote === n.id}
              <textarea class="area" rows="2" bind:value={editDraft}></textarea>
              <div class="btns">
                <button class="primary" onclick={() => saveEdit(n.id)}>Lưu</button>
                <button class="ghost" onclick={() => (editingNote = null)}>Huỷ</button>
              </div>
            {:else}
              <div class="nbody">{n.body}</div>
              <div class="acts">
                <button class="a" title="Ghim" onclick={() => prod.pinNote(n.id, !n.pinned)}>{n.pinned ? "★" : "☆"}</button>
                <button class="a" title="Sửa" onclick={() => { editingNote = n.id; editDraft = n.body; }}>✎</button>
                <button class="a del" title="Xoá" onclick={() => prod.deleteNote(n.id)}>🗑</button>
              </div>
            {/if}
          </li>
        {/each}
      </ul>
    {/if}
  </Panel>
{:else if tab === "tasks"}
  <Panel title="Tasks">
    <div class="row2">
      <input class="inp" type="text" placeholder="Việc cần làm…" bind:value={taskDraft}
        onkeydown={(e) => e.key === "Enter" && submitTask()} />
      <button class="primary" onclick={submitTask}>Thêm</button>
    </div>
    {#if prod.tasks.length === 0}
      <p class="note">Chưa có việc.</p>
    {:else}
      <ul class="list">
        {#each prod.tasks as t (t.id)}
          <li class="item task" class:done={t.done}>
            <label class="chk">
              <input type="checkbox" checked={t.done} onchange={() => prod.toggleTask(t.id)} />
              <span class="tt">{t.title}</span>
            </label>
            <button class="a del" onclick={() => prod.deleteTask(t.id)}>✕</button>
          </li>
        {/each}
      </ul>
    {/if}
  </Panel>
{:else if tab === "reminders"}
  <Panel title="Reminders">
    <div class="row2">
      <input class="inp" type="text" placeholder="Nhắc…" bind:value={remDraft} />
      <input class="inp" type="datetime-local" bind:value={remWhen} />
      <button class="primary" onclick={submitReminder}>Thêm</button>
    </div>
    {#if prod.reminders.length === 0}
      <p class="note">Chưa có nhắc nhở.</p>
    {:else}
      <ul class="list">
        {#each prod.reminders as r (r.id)}
          <li class="item task" class:done={r.done}>
            <label class="chk">
              <input type="checkbox" checked={r.done} onchange={() => prod.completeReminder(r.id)} />
              <span class="tt">{r.body}</span>
            </label>
            <span class="when">{new Date(r.remind_at).toLocaleString()}{#if r.sent && !r.done} · 🔔{/if}</span>
            <button class="a del" onclick={() => prod.deleteReminder(r.id)}>✕</button>
          </li>
        {/each}
      </ul>
    {/if}
    <p class="note">Nhắc tới hạn sẽ sinh thông báo thật trong Notification Center.</p>
  </Panel>
{/if}

{#if prod.error}<p class="err">{prod.error}</p>{/if}

<style>
  .tabs {
    display: flex;
    gap: 6px;
    margin-bottom: 16px;
    flex-wrap: wrap;
  }
  .t {
    padding: 7px 14px;
    border-radius: 999px;
    background: transparent;
    border: 1px solid transparent;
    color: var(--nx-text-2);
    font-size: 13px;
    cursor: pointer;
  }
  .t.active {
    color: var(--nx-text);
    background: color-mix(in srgb, var(--nx-accent) 20%, transparent);
    border-color: color-mix(in srgb, var(--nx-accent) 45%, transparent);
    font-weight: 600;
  }
  .big {
    font-size: 44px;
    font-weight: 700;
    font-variant-numeric: tabular-nums;
    text-align: center;
    margin: 8px 0;
  }
  .lbl {
    text-align: center;
    color: var(--nx-text-2);
    font-size: 13px;
    margin-bottom: 12px;
  }
  .phase {
    text-align: center;
    font-size: 13px;
    font-weight: 700;
    text-transform: uppercase;
    letter-spacing: 1px;
  }
  .phase.work {
    color: var(--nx-accent);
  }
  .phase.break {
    color: var(--nx-success);
  }
  .btns {
    display: flex;
    gap: 10px;
    justify-content: center;
    margin: 12px 0;
  }
  .form {
    display: flex;
    flex-direction: column;
    gap: 10px;
  }
  .quick {
    display: flex;
    gap: 6px;
    flex-wrap: wrap;
  }
  .chip {
    padding: 6px 12px;
    border-radius: 999px;
    border: 1px solid rgba(255, 255, 255, 0.12);
    background: transparent;
    color: var(--nx-text-2);
    font-size: 13px;
  }
  .chip.on {
    background: var(--nx-accent);
    color: #0a0a0c;
    border-color: transparent;
    font-weight: 600;
  }
  .inp {
    padding: 9px 12px;
    border-radius: var(--nx-radius-sm);
    border: 1px solid rgba(255, 255, 255, 0.12);
    background: var(--nx-bg-2);
    color: var(--nx-text);
    font-size: 13px;
    user-select: text;
  }
  .inp.sm {
    width: 70px;
  }
  .durs {
    display: flex;
    gap: 16px;
    margin-top: 12px;
    font-size: 12px;
    color: var(--nx-text-2);
  }
  .durs label {
    display: flex;
    align-items: center;
    gap: 8px;
  }
  .row2 {
    display: flex;
    gap: 8px;
    margin-bottom: 12px;
    flex-wrap: wrap;
  }
  .row2 .inp {
    flex: 1;
    min-width: 140px;
  }
  .area {
    width: 100%;
    padding: 9px 12px;
    border-radius: var(--nx-radius-sm);
    border: 1px solid rgba(255, 255, 255, 0.12);
    background: var(--nx-bg-2);
    color: var(--nx-text);
    font-size: 13px;
    resize: vertical;
    font-family: inherit;
    user-select: text;
  }
  .list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .item {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 10px 12px;
    background: var(--nx-bg-2);
    border-radius: var(--nx-radius-sm);
  }
  .nbody {
    flex: 1;
    font-size: 13px;
    white-space: pre-wrap;
    user-select: text;
  }
  .chk {
    display: flex;
    align-items: center;
    gap: 10px;
    flex: 1;
    min-width: 0;
    cursor: pointer;
  }
  .tt {
    font-size: 14px;
  }
  .task.done .tt {
    text-decoration: line-through;
    color: var(--nx-text-2);
  }
  .when {
    font-size: 11px;
    color: var(--nx-text-2);
    white-space: nowrap;
  }
  .acts {
    display: flex;
    gap: 4px;
  }
  .a {
    background: transparent;
    border: none;
    color: var(--nx-text-2);
    font-size: 14px;
    padding: 4px 6px;
    cursor: pointer;
  }
  .a:hover {
    color: var(--nx-text);
  }
  .a.del:hover {
    color: var(--nx-danger);
  }
  button.primary {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    background: var(--nx-accent);
    color: #0a0a0c;
    font-weight: 600;
    font-size: 13px;
    border: none;
    cursor: pointer;
  }
  button.ghost {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    background: transparent;
    color: var(--nx-text);
    border: 1px solid rgba(255, 255, 255, 0.14);
    font-size: 13px;
    cursor: pointer;
  }
  button.danger {
    padding: 9px 14px;
    border-radius: var(--nx-radius-sm);
    background: color-mix(in srgb, var(--nx-danger) 16%, transparent);
    color: var(--nx-danger);
    border: 1px solid color-mix(in srgb, var(--nx-danger) 45%, transparent);
    font-size: 13px;
    cursor: pointer;
  }
  .note {
    font-size: 12px;
    color: var(--nx-text-2);
    margin: 6px 0 0;
  }
  .err {
    margin-top: 12px;
    font-size: 12px;
    color: var(--nx-danger);
  }
</style>
