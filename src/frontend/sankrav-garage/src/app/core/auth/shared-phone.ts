import { inTransaction, OUTBOX_FILES_STORE, OUTBOX_STORE } from '../storage/garage-idb';
import { clearAllIntakeDrafts } from '../jobs/intake-draft.storage';

const KEY = 'garage.sharedPhone';

export function isSharedPhone(): boolean {
  try {
    return localStorage.getItem(KEY) === 'true';
  } catch {
    return true;
  }
}

export function setSharedPhone(enabled: boolean): void {
  localStorage.setItem(KEY, String(enabled));
}

export function clearSharedData(): Promise<void> {
  clearAllIntakeDrafts();
  return inTransaction([OUTBOX_STORE, OUTBOX_FILES_STORE], 'readwrite', (tx) => {
    tx.objectStore(OUTBOX_STORE).clear();
    tx.objectStore(OUTBOX_FILES_STORE).clear();
  });
}
