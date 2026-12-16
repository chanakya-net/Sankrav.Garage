import type { OutboxFiles, OutboxItem } from './outbox.model';
import { itemLockName } from './outbox.model';
import type { OutboxStore } from './outbox.store';

/** What came back for one send. status 0: no answer (offline, timeout, or the page was suspended). */
export type SendResult =
  | { readonly status: number; readonly body: unknown }
  | { readonly status: 0; readonly reason: 'network' | 'timeout' };

/** Page: HttpClient through the auth interceptor. Service worker: fetch with the IndexedDB session. */
export interface OutboxTransport {
  send(item: OutboxItem, files: OutboxFiles | null): Promise<SendResult>;
}

/** Runs `work` only if nobody else (another tab, the service worker) holds the item; else resolves 'busy'. */
export type ItemLock = <T>(name: string, work: () => Promise<T>) => Promise<T | 'busy'>;

export interface NetworkHints {
  readonly effectiveType?: string;
  readonly saveData?: boolean;
}

export interface DrainDeps {
  readonly store: OutboxStore;
  readonly transport: OutboxTransport;
  readonly lock?: ItemLock;
  readonly network?: () => NetworkHints | undefined;
  readonly now?: () => number;
  /** Checked before every send; true stops the run (sign-out, another person). */
  readonly shouldStop?: () => boolean;
  readonly onSent?: (item: OutboxItem, body: unknown) => void;
  readonly onChange?: () => void;
}

export interface DrainResult {
  readonly sent: number;
  readonly failed: number;
  /** Items still Waiting after this run, due later or retried later. */
  readonly waiting: number;
  /** signed-out: a 401 or a stop request ended the run; items stay Waiting. */
  readonly stoppedBy: 'signed-out' | null;
  readonly limitTrace: readonly number[];
}

const RETRY_STATUSES = new Set([408, 425, 429, 500, 502, 503, 504]);
const RETRY_CODES = new Set(['Photo.BodyIncomplete', 'Photo.StorageUnavailable']);
const BACKOFF_MS = [10_000, 30_000, 120_000, 600_000];

export type Verdict =
  | { readonly kind: 'sent' }
  | { readonly kind: 'retry'; readonly timedOut: boolean }
  | { readonly kind: 'stop' }
  | { readonly kind: 'failed'; readonly code: string };

export function classify(result: SendResult): Verdict {
  if (result.status === 0) {
    return { kind: 'retry', timedOut: 'reason' in result && result.reason === 'timeout' };
  }
  if (result.status === 200 || result.status === 201) {
    return { kind: 'sent' };
  }
  if (result.status === 401) {
    return { kind: 'stop' };
  }
  const code = problemCode('body' in result ? result.body : null);
  if (RETRY_STATUSES.has(result.status) || (code !== null && RETRY_CODES.has(code))) {
    return { kind: 'retry', timedOut: false };
  }
  return { kind: 'failed', code: code ?? `http-${result.status}` };
}

export function backoffMs(attempts: number): number {
  return BACKOFF_MS[Math.min(Math.max(attempts, 1), BACKOFF_MS.length) - 1];
}

function problemCode(body: unknown): string | null {
  const code = (body as { code?: unknown } | null)?.code;
  return typeof code === 'string' && code.trim() ? code.trim() : null;
}

/**
 * 2 at once by default and at most 3 on a fast network. Drops to 1 on 2G, saveData or after a timeout,
 * and climbs one step after three successes in a row (decision S3-6).
 */
export class AdaptiveLimit {
  private level: number;
  private streak = 0;
  readonly trace: number[] = [];

  constructor(private readonly hints: () => NetworkHints | undefined) {
    this.level = Math.min(2, this.ceiling());
    this.trace.push(this.level);
  }

  get current(): number {
    return this.level;
  }

  succeeded(): void {
    this.streak++;
    if (this.streak >= 3 && this.level < this.ceiling()) {
      this.level++;
      this.streak = 0;
      this.trace.push(this.level);
    }
  }

  timedOut(): void {
    this.streak = 0;
    if (this.level !== 1) {
      this.level = 1;
      this.trace.push(1);
    }
  }

  private ceiling(): number {
    const hints = this.hints() ?? {};
    if (hints.saveData || hints.effectiveType === 'slow-2g' || hints.effectiveType === '2g') {
      return 1;
    }
    return hints.effectiveType === '4g' ? 3 : 2;
  }
}

const noLock: ItemLock = (_name, work) => work();

/**
 * Sends the owner's Waiting items, oldest first. `force` ignores back-off (the network just came back).
 * Every step reads the item again, because another tab or the service worker may have sent it.
 */
export async function drainOutbox(owner: string, deps: DrainDeps, force = false): Promise<DrainResult> {
  const now = deps.now ?? Date.now;
  const lock = deps.lock ?? noLock;
  const limit = new AdaptiveLimit(deps.network ?? (() => undefined));
  const queue = (await deps.store.list(owner)).filter(
    (item) => item.state === 'waiting' && (force || item.nextAttemptAt <= now()),
  );
  let sent = 0;
  let failed = 0;
  let stoppedBy: DrainResult['stoppedBy'] = null;
  const running = new Set<Promise<void>>();

  const sendOne = async (queued: OutboxItem): Promise<void> => {
    const outcome = await lock(itemLockName(queued.id), async () => {
      const item = await deps.store.get(queued.id);
      if (!item || item.state !== 'waiting' || stoppedBy || deps.shouldStop?.()) {
        stoppedBy ??= deps.shouldStop?.() ? 'signed-out' : null;
        return;
      }
      const files = item.kind === 'photo' ? await deps.store.files(item.id) : null;
      if (item.kind === 'photo' && !files) {
        await deps.store.update({ ...item, state: 'failed', failure: 'Photo.FileMissing' });
        failed++;
        return;
      }
      const result = await deps.transport.send(item, files);
      const verdict = classify(result);
      await settle(item, verdict);
      if (verdict.kind === 'sent') {
        deps.onSent?.(item, 'body' in result ? result.body : null);
      }
    });
    if (outcome === 'busy') {
      return;
    }
    deps.onChange?.();
  };

  const settle = async (item: OutboxItem, verdict: Verdict): Promise<void> => {
    switch (verdict.kind) {
      case 'sent':
        await deps.store.remove(item.id);
        limit.succeeded();
        sent++;
        return;
      case 'stop':
        stoppedBy = 'signed-out';
        return;
      case 'failed':
        await deps.store.update({ ...item, state: 'failed', failure: verdict.code, attempts: item.attempts + 1 });
        failed++;
        return;
      case 'retry': {
        if (verdict.timedOut) {
          limit.timedOut();
        }
        const attempts = item.attempts + 1;
        await deps.store.update({ ...item, attempts, nextAttemptAt: now() + backoffMs(attempts) });
      }
    }
  };

  const tracked = (item: OutboxItem, body: (item: OutboxItem) => Promise<void>) => {
    const run: Promise<void> = body(item).finally(() => running.delete(run));
    running.add(run);
  };

  while (queue.length > 0 || running.size > 0) {
    while (!stoppedBy && queue.length > 0 && running.size < limit.current) {
      tracked(queue.shift() as OutboxItem, sendOne);
    }
    if (running.size === 0) {
      break;
    }
    await Promise.race(running);
  }

  const left = (await deps.store.list(owner)).filter((item) => item.state === 'waiting').length;
  return { sent, failed, waiting: left, stoppedBy, limitTrace: limit.trace };
}

/** The multipart body for PUT /api/jobs/{jobId}/photos/{photoId}; field names match UploadJobPhotoForm. */
export function photoForm(item: Extract<OutboxItem, { kind: 'photo' }>, files: OutboxFiles): FormData {
  const form = new FormData();
  form.append('photo', new Blob([files.photo], { type: 'image/jpeg' }), 'photo.jpg');
  form.append('preview', new Blob([files.preview], { type: 'image/jpeg' }), 'preview.jpg');
  form.append('sha256', item.sha256);
  form.append('kind', item.photoKind);
  form.append('takenAt', item.evidence.takenAt);
  form.append('takenAtSource', item.evidence.takenAtSource);
  form.append('locationSource', item.evidence.locationSource);
  for (const [name, value] of [
    ['latitude', item.evidence.latitude],
    ['longitude', item.evidence.longitude],
    ['locationAccuracyM', item.evidence.locationAccuracyM],
  ] as const) {
    if (value !== null) {
      form.append(name, value.toString());
    }
  }
  return form;
}

export function sendPath(item: OutboxItem): { method: 'PUT' | 'POST'; url: string } {
  return item.kind === 'photo'
    ? { method: 'PUT', url: `/api/jobs/${item.jobId}/photos/${item.id}` }
    : { method: 'POST', url: `/api/jobs/${item.jobId}/notes` };
}

/** Photos may take a while on 3G; a note is small. */
export function sendTimeoutMs(item: OutboxItem): number {
  return item.kind === 'photo' ? 90_000 : 20_000;
}
