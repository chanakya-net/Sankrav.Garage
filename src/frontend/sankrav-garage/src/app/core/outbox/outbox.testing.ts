import type { PhotoEvidence } from '../photos/photo-evidence';
import type { NoteOutboxItem, OutboxFiles, OutboxItem, PhotoOutboxItem } from './outbox.model';
import { ownerKey } from './outbox.model';
import type { ItemLock } from './outbox-sender';

export const OWNER = ownerKey('u1', 'w1');

const EVIDENCE: PhotoEvidence = {
  takenAt: '2026-12-17T04:00:00.000Z',
  takenAtSource: 'File',
  latitude: 18.520433,
  longitude: 73.85675,
  locationAccuracyM: 6,
  locationSource: 'File',
};

export function photoItem(id: string, overrides: Partial<PhotoOutboxItem> = {}): PhotoOutboxItem {
  return {
    id,
    owner: OWNER,
    userId: 'u1',
    workshopId: 'w1',
    jobId: 'j1',
    createdAt: Number(id.replace(/\D/g, '')) || 1,
    state: 'waiting',
    attempts: 0,
    nextAttemptAt: 0,
    failure: null,
    kind: 'photo',
    photoKind: 'Outside',
    sha256: 'ab'.repeat(32),
    width: 2560,
    height: 1920,
    bytes: 3,
    evidence: EVIDENCE,
    ...overrides,
  };
}

export function noteItem(id: string, body = 'Pads fitted'): NoteOutboxItem {
  return { ...photoItem(id), kind: 'note', body } as unknown as NoteOutboxItem;
}

export const FILES: OutboxFiles = { photo: new Uint8Array([1, 2, 3]).buffer, preview: new Uint8Array([4]).buffer };

/** Web Locks as the browser does them, in memory: exclusive waits, ifAvailable gives null when held. */
export function memoryLocks(): Pick<LockManager, 'request'> & { itemLock: ItemLock } {
  const tails = new Map<string, Promise<unknown>>();
  const held = new Set<string>();
  const request = ((name: string, options: LockOptions, callback: (lock: Lock | null) => Promise<unknown>) => {
    if (options.ifAvailable && held.has(name)) {
      return callback(null);
    }
    const previous = tails.get(name) ?? Promise.resolve();
    const run = previous.then(async () => {
      held.add(name);
      try {
        return await callback({ name, mode: 'exclusive' } as Lock);
      } finally {
        held.delete(name);
      }
    });
    tails.set(name, run.catch(() => undefined));
    if (options.ifAvailable) {
      held.add(name);
    }
    return run;
  }) as LockManager['request'];
  const itemLock: ItemLock = (name, work) =>
    request(name, { ifAvailable: true }, (lock) => (lock ? work() : Promise.resolve('busy' as const))) as Promise<never>;
  return { request, itemLock };
}

export function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => (resolve = r));
  return { promise, resolve };
}

export type { OutboxItem };
