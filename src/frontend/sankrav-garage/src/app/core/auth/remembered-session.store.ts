import { AUTH_STORE, inTransaction, requestResult } from '../storage/garage-idb';
import { type StoredAuthSession, parseStoredSession } from './session-record';

const REMEMBERED_KEY = 'remembered';

/** The "remember me" session in IndexedDB, readable by the service worker (decision S3-7). */
export async function readRememberedSession(): Promise<StoredAuthSession | null> {
  const raw = await inTransaction(AUTH_STORE, 'readonly', (tx) => requestResult(tx.objectStore(AUTH_STORE).get(REMEMBERED_KEY)));
  return parseStoredSession(raw, true);
}

export function writeRememberedSession(session: StoredAuthSession): Promise<void> {
  return inTransaction(AUTH_STORE, 'readwrite', (tx) => {
    tx.objectStore(AUTH_STORE).put(session, REMEMBERED_KEY);
  });
}

/** The delete request is issued synchronously inside this call; callers need not await it. */
export function deleteRememberedSession(): Promise<void> {
  return inTransaction(AUTH_STORE, 'readwrite', (tx) => {
    tx.objectStore(AUTH_STORE).delete(REMEMBERED_KEY);
  });
}
