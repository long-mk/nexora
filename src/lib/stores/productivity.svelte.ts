import { api } from "../api";
import type { Note, ProdState, Reminder, Task } from "../types";

class ProductivityStore {
  state = $state<ProdState | null>(null);
  notes = $state<Note[]>([]);
  tasks = $state<Task[]>([]);
  reminders = $state<Reminder[]>([]);
  error = $state("");

  async loadState() {
    try {
      this.state = await api.prodState();
    } catch (e) {
      this.error = String(e);
    }
  }

  async loadAll() {
    await Promise.all([this.loadState(), this.loadNotes(), this.loadTasks(), this.loadReminders()]);
  }

  // Timer
  async timerStart(seconds: number, label: string) {
    await api.timerStart(seconds, label || "Bộ đếm");
    await this.loadState();
  }
  async timerPause() {
    await api.timerPause();
    await this.loadState();
  }
  async timerResume() {
    await api.timerResume();
    await this.loadState();
  }
  async timerStop() {
    await api.timerStop();
    await this.loadState();
  }

  // Pomodoro
  async pomoStart() {
    await api.pomodoroStart();
    await this.loadState();
  }
  async pomoPause() {
    await api.pomodoroPause();
    await this.loadState();
  }
  async pomoReset() {
    await api.pomodoroReset();
    await this.loadState();
  }
  async pomoSet(work: number, brk: number) {
    await api.pomodoroSet(work, brk);
    await this.loadState();
  }

  // Notes
  async loadNotes() {
    this.notes = await api.notesList();
  }
  async addNote(body: string) {
    await api.notesAdd(body);
    await this.loadNotes();
  }
  async updateNote(id: number, body: string) {
    await api.notesUpdate(id, body);
    await this.loadNotes();
  }
  async pinNote(id: number, pinned: boolean) {
    await api.notesPin(id, pinned);
    await this.loadNotes();
  }
  async deleteNote(id: number) {
    await api.notesDelete(id);
    await this.loadNotes();
  }

  // Tasks
  async loadTasks() {
    this.tasks = await api.tasksList();
  }
  async addTask(title: string, priority = 1) {
    await api.tasksAdd(title, priority);
    await this.loadTasks();
  }
  async toggleTask(id: number) {
    await api.tasksToggle(id);
    await this.loadTasks();
  }
  async deleteTask(id: number) {
    await api.tasksDelete(id);
    await this.loadTasks();
  }

  // Reminders
  async loadReminders() {
    this.reminders = await api.remindersList();
  }
  async addReminder(body: string, remindAt: number) {
    await api.remindersAdd(body, remindAt);
    await this.loadReminders();
  }
  async completeReminder(id: number) {
    await api.remindersComplete(id);
    await this.loadReminders();
  }
  async deleteReminder(id: number) {
    await api.remindersDelete(id);
    await this.loadReminders();
  }
}

export const productivity = new ProductivityStore();
