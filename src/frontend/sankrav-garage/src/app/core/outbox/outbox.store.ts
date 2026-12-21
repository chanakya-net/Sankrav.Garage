import { OUTBOX_FILES_STORE, OUTBOX_STORE, OWNER_INDEX, inTransaction, requestResult } from '../storage/garage-idb';
import type { OutboxFiles, OutboxItem } from './outbox.model';

/** The queue on the phone. Every write commits before the caller goes on (save before send). */
export interface OutboxStore {
  add(item: OutboxItem, files: OutboxFiles | null): Promise<void>;
  list(owner: string): Promise<OutboxItem[]>;
  get(id: string): Promise<OutboxItem | null>;
  files(id: string): Promise<OutboxFiles | null>;
  update(item: OutboxItem): Promise<void>;
  remove(id: string): Promise<void>;
  countByUser(userId: string): Promise<number>;
}

export const indexedDbOutbox: OutboxStore = {
  add: (item, files) =>
    inTransaction([OUTBOX_STORE, OUTBOX_FILES_STORE], 'readwrite', (tx) => {
      tx.objectStore(OUTBOX_STORE).put(item);
      if (files) {
        tx.objectStore(OUTBOX_FILES_STORE).put(files, item.id);
      }
    }),
  list: (owner) =>
    inTransaction(OUTBOX_STORE, 'readonly', (tx) =>
      requestResult(tx.objectStore(OUTBOX_STORE).index(OWNER_INDEX).getAll(owner) as IDBRequest<OutboxItem[]>),
    ).then((items) => items.sort((a, b) => a.createdAt - b.createdAt)),
  get: (id) =>
    inTransaction(OUTBOX_STORE, 'readonly', (tx) =>
      requestResult(tx.objectStore(OUTBOX_STORE).get(id) as IDBRequest<OutboxItem | undefined>),
    ).then((item) => item ?? null),
  files: (id) =>
    inTransaction(OUTBOX_FILES_STORE, 'readonly', (tx) =>
      requestResult(tx.objectStore(OUTBOX_FILES_STORE).get(id) as IDBRequest<OutboxFiles | undefined>),
    ).then((files) => files ?? null),
  update: (item) =>
    inTransaction(OUTBOX_STORE, 'readwrite', async (tx) => {
      const store = tx.objectStore(OUTBOX_STORE);
      // A late upload failure must not recreate a record removed at shared-phone sign-out.
      if (await requestResult(store.getKey(item.id))) store.put(item);
    }),
  remove: (id) =>
    inTransaction([OUTBOX_STORE, OUTBOX_FILES_STORE], 'readwrite', (tx) => {
      tx.objectStore(OUTBOX_STORE).delete(id);
      tx.objectStore(OUTBOX_FILES_STORE).delete(id);
    }),
  countByUser: (userId) =>
    inTransaction(OUTBOX_STORE, 'readonly', (tx) =>
      requestResult(tx.objectStore(OUTBOX_STORE).getAll() as IDBRequest<OutboxItem[]>),
    ).then((items) => items.filter((item) => item.userId === userId).length),
};
