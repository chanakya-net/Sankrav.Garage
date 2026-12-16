/**
 * The one IndexedDB database the page and the service worker share. Plain IndexedDB, no library, so the
 * service worker bundle stays small. Stores:
 * - auth: the "remember me" session (key "remembered"), decision S3-7.
 * - outbox: small records for photos and notes waiting to be sent, keyed by id, indexed by owner.
 * - outbox-files: the compressed photo and preview bytes, kept apart so listing the queue never loads them.
 */
export const GARAGE_DB_NAME = 'sankrav-garage';
const GARAGE_DB_VERSION = 1;
export const AUTH_STORE = 'auth';
export const OUTBOX_STORE = 'outbox';
export const OUTBOX_FILES_STORE = 'outbox-files';
export const OWNER_INDEX = 'owner';

let opening: Promise<IDBDatabase> | null = null;

export function openGarageDb(): Promise<IDBDatabase> {
  const factory = globalThis.indexedDB;
  if (!factory) {
    return Promise.reject(new Error('IndexedDB is not available'));
  }
  opening ??= new Promise<IDBDatabase>((resolve, reject) => {
    const request = factory.open(GARAGE_DB_NAME, GARAGE_DB_VERSION);
    request.onupgradeneeded = () => {
      const db = request.result;
      if (!db.objectStoreNames.contains(AUTH_STORE)) {
        db.createObjectStore(AUTH_STORE);
      }
      if (!db.objectStoreNames.contains(OUTBOX_STORE)) {
        db.createObjectStore(OUTBOX_STORE, { keyPath: 'id' }).createIndex(OWNER_INDEX, 'owner');
      }
      if (!db.objectStoreNames.contains(OUTBOX_FILES_STORE)) {
        db.createObjectStore(OUTBOX_FILES_STORE);
      }
    };
    request.onsuccess = () => {
      const db = request.result;
      // A newer version opened in another tab: let it upgrade, and reopen on next use.
      db.onversionchange = () => {
        db.close();
        opening = null;
      };
      db.onclose = () => {
        opening = null;
      };
      resolve(db);
    };
    request.onerror = () => {
      opening = null;
      reject(request.error ?? new Error('IndexedDB open failed'));
    };
  });
  return opening;
}

/** Runs one transaction and resolves with what `work` returned, once the transaction has committed. */
export async function inTransaction<T>(
  stores: string | string[],
  mode: IDBTransactionMode,
  work: (tx: IDBTransaction) => T | Promise<T>,
): Promise<T> {
  const db = await openGarageDb();
  const tx = db.transaction(stores, mode);
  const done = new Promise<void>((resolve, reject) => {
    tx.oncomplete = () => resolve();
    tx.onerror = () => reject(tx.error ?? new Error('IndexedDB transaction failed'));
    tx.onabort = () => reject(tx.error ?? new Error('IndexedDB transaction aborted'));
  });
  const result = await work(tx);
  await done;
  return result;
}

export function requestResult<T>(request: IDBRequest<T>): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB request failed'));
  });
}

/** Tests only: forget the cached connection so a fresh fake database is used. */
export function resetGarageDbConnection(): void {
  opening = null;
}
