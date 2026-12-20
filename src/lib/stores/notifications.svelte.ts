import { api } from "../api";
import type { Notification } from "../types";

class NotificationsStore {
  items = $state<Notification[]>([]);
  unread = $state(0);
  dnd = $state(false);
  loading = $state(false);

  async load() {
    this.loading = true;
    try {
      this.items = await api.notificationsList(false);
      this.unread = await api.notificationsUnread();
      this.dnd = await api.notificationsDndGet();
    } catch (err) {
      console.error("[NEXORA] notifications load failed", err);
    } finally {
      this.loading = false;
    }
  }

  async refresh() {
    this.items = await api.notificationsList(false);
    this.unread = await api.notificationsUnread();
  }

  async markRead(id: number) {
    await api.notificationsMarkRead(id);
    await this.refresh();
  }
  async markAllRead() {
    await api.notificationsMarkAllRead();
    await this.refresh();
  }
  async dismiss(id: number) {
    await api.notificationsDismiss(id);
    await this.refresh();
  }
  async clear() {
    await api.notificationsClear();
    await this.refresh();
  }
  async setDnd(v: boolean) {
    this.dnd = v;
    await api.notificationsDndSet(v);
  }
}

export const notifications = new NotificationsStore();
