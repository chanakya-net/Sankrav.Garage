/// <reference lib="webworker" />
/**
 * Bundled into garage-background-sync.js by scripts/finalize-service-worker.mjs and loaded by
 * service-worker/protected-api-worker.js before Angular's worker. Android only: iPhone has no
 * Background Sync, and there the page drains the queue when the app is opened (S3-4).
 * Nothing here touches a cache: /api responses are never stored (Shared-Phone & PWA Safety).
 */
import { readRememberedSession, writeRememberedSession } from '../auth/remembered-session.store';
import type { StoredAuthSession } from '../auth/session-record';
import { fetchTransport } from './fetch-transport';
import { OUTBOX_SYNC_TAG, ownerKey } from './outbox.model';
import { type ItemLock, drainOutbox } from './outbox-sender';
import { indexedDbOutbox } from './outbox.store';
import { WorkerSession } from './worker-session';

declare const self: ServiceWorkerGlobalScope;

interface SyncEvent extends ExtendableEvent {
  readonly tag: string;
  readonly lastChance: boolean;
}

const AUTH_CHANNEL = 'sankrav-garage.auth.session';
const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel(AUTH_CHANNEL) : null;
/** Chrome can start a new sync run before the last one ends; a sign-out must stop every one of them. */
const active = new Set<WorkerSession>();

channel?.addEventListener('message', (event: MessageEvent<{ type?: string }>) => {
  if (event.data?.type === 'SESSION_CLEARED') {
    active.forEach((session) => session.clear());
  }
});

self.addEventListener('sync', (event) => {
  const sync = event as SyncEvent;
  if (sync.tag === OUTBOX_SYNC_TAG) {
    sync.waitUntil(runBackgroundUpload());
  }
});

export async function runBackgroundUpload(): Promise<void> {
  const session = new WorkerSession({
    read: readRememberedSession,
    write: writeRememberedSession,
    fetch: (input, init) => fetch(input, init),
    locks: navigator.locks ?? null,
    announce: (next: StoredAuthSession) => channel?.postMessage({ type: 'SESSION_UPDATED', session: next, source: 'worker' }),
  });
  active.add(session);
  try {
    const start = await session.current();
    const workshopId = start?.activeWorkshop?.workshopId;
    if (!start || !workshopId) {
      return;
    }
    const result = await drainOutbox(ownerKey(start.user.id, workshopId), {
      store: indexedDbOutbox,
      transport: fetchTransport(session, start.user.id, (input, init) => fetch(input, init)),
      lock: navigatorLock,
      network: () => (navigator as WorkerNavigator & { connection?: { effectiveType?: string; saveData?: boolean } }).connection,
      shouldStop: () => session.isCleared,
    }, true);
    // Rejecting asks Chrome to retry later with its own back-off; a stopped run waits for the page.
    if (result.waiting > 0 && result.stoppedBy === null) {
      throw new Error('Photos still waiting');
    }
  } finally {
    active.delete(session);
  }
}

const navigatorLock: ItemLock = (name, work) =>
  navigator.locks
    ? navigator.locks.request(name, { ifAvailable: true }, (lock) => (lock ? work() : Promise.resolve('busy' as const)))
    : work();
