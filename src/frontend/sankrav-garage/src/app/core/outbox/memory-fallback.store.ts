import type { OutboxFiles, OutboxItem } from './outbox.model';
import type { OutboxStore } from './outbox.store';

/**
 * When the phone refuses to store (full, or a private mode without IndexedDB) the item is kept in memory
 * and sent from there. It is lost if the app closes before it is sent; `onFallback` lets the screen say so.
 */
export function withMemoryFallback(primary: OutboxStore, onFallback: () => void): OutboxStore & { clearMemory(): void } {
  const items = new Map<string, OutboxItem>();
  const files = new Map<string, OutboxFiles>();
  const safe = async <T>(run: () => Promise<T>, fallback: T): Promise<T> => {
    try {
      return await run();
    } catch {
      return fallback;
    }
  };
  return {
    clearMemory() {
      items.clear();
      files.clear();
    },
    async add(item, itemFiles) {
      try {
        await primary.add(item, itemFiles);
      } catch {
        items.set(item.id, item);
        if (itemFiles) {
          files.set(item.id, itemFiles);
        }
        onFallback();
      }
    },
    async list(owner) {
      const stored = await safe(() => primary.list(owner), []);
      const memory = [...items.values()].filter((item) => item.owner === owner);
      return [...stored, ...memory].sort((a, b) => a.createdAt - b.createdAt);
    },
    async get(id) {
      return items.get(id) ?? safe(() => primary.get(id), null);
    },
    async files(id) {
      return files.get(id) ?? safe(() => primary.files(id), null);
    },
    async update(item) {
      if (items.has(item.id)) {
        items.set(item.id, item);
        return;
      }
      await primary.update(item);
    },
    async remove(id) {
      if (items.delete(id)) {
        files.delete(id);
        return;
      }
      await primary.remove(id);
    },
    async countByUser(userId) {
      const stored = await safe(() => primary.countByUser(userId), 0);
      return stored + [...items.values()].filter((item) => item.userId === userId).length;
    },
  };
}
