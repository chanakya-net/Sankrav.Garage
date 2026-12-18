import { OUTBOX_FILES_STORE, OUTBOX_STORE, OWNER_INDEX, inTransaction, requestResult } from '../storage/garage-idb';
import type { OutboxItem } from './outbox.model';

/** The worker only claims waiting items. Publish the entire intake batch in one transaction after confirmation. */
export async function finishIntakePhotos(owner: string | null, target?: string, jobId?: string): Promise<void> {
  if (!globalThis.indexedDB) return;
  await inTransaction([OUTBOX_STORE, OUTBOX_FILES_STORE], 'readwrite', async (tx) => {
    const rows = tx.objectStore(OUTBOX_STORE);
    const request = owner ? rows.index(OWNER_INDEX).getAll(owner) : rows.getAll();
    const items = await requestResult(request as IDBRequest<OutboxItem[]>);
    for (const item of items) {
      if (item.state !== 'draft' || (target && item.jobId !== target)) continue;
      if (jobId) {
        rows.put({ ...item, jobId, state: 'waiting' });
      } else {
        rows.delete(item.id);
        tx.objectStore(OUTBOX_FILES_STORE).delete(item.id);
      }
    }
  });
}
