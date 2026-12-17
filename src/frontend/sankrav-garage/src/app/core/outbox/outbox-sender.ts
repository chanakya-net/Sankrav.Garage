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
  /**
   * Resolves when new items were saved while this run is going (the page passes its notifier). The run
   * then fills free slots at once instead of waiting for the items already in flight (decision S3-6).
   */
  moreWork?: () => Promise<void>;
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
/** Concurrency.Conflict: a 409 for database lock contention (a note or photo raced a job write); sending again is safe. */
const RETRY_CODES = new Set(['Photo.BodyIncomplete', 'Photo.StorageUnavailable', 'Concurrency.Conflict']);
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
  const run: DrainRun = {
    deps,
    now,
    limit: new AdaptiveLimit(deps.network ?? (() => undefined)),
    sent: 0,
    failed: 0,
    stoppedBy: null,
  };
  const started = new Set<string>();
  const due = async (): Promise<OutboxItem[]> =>
    (await deps.store.list(owner)).filter(
      (item) => item.state === 'waiting' && !started.has(item.id) && (force || item.nextAttemptAt <= now()),
    );

  const sendOne = async (queued: OutboxItem): Promise<void> => {
    const outcome = await lock(itemLockName(queued.id), async () => {
      const item = await deps.store.get(queued.id);
      if (!item || item.state !== 'waiting' || run.stoppedBy || deps.shouldStop?.()) {
        run.stoppedBy ??= deps.shouldStop?.() ? 'signed-out' : null;
        return;
      }
      const files = item.kind === 'photo' ? await deps.store.files(item.id) : null;
      if (item.kind === 'photo' && !files) {
        await deps.store.update({ ...item, state: 'failed', failure: 'Photo.FileMissing' });
        run.failed++;
        return;
      }
      const result = await deps.transport.send(item, files);
      const verdict = classify(result);
      await settle(run, item, verdict);
      if (verdict.kind === 'sent') {
        deps.onSent?.(item, 'body' in result ? result.body : null);
      }
    });
    if (outcome !== 'busy') {
      deps.onChange?.();
    }
  };

  await fillSlots(run, await due(), due, started, sendOne);
  const left = (await deps.store.list(owner)).filter((item) => item.state === 'waiting').length;
  return { sent: run.sent, failed: run.failed, waiting: left, stoppedBy: run.stoppedBy, limitTrace: run.limit.trace };
}

interface DrainRun {
  readonly deps: DrainDeps;
  readonly now: () => number;
  readonly limit: AdaptiveLimit;
  sent: number;
  failed: number;
  stoppedBy: DrainResult['stoppedBy'];
}

/**
 * Keeps up to `limit.current` sends going. Each item is tried at most once per run; anything saved
 * meanwhile joins as soon as a slot is free, instead of waiting for the sends already in flight.
 */
async function fillSlots(
  run: DrainRun,
  queue: OutboxItem[],
  due: () => Promise<OutboxItem[]>,
  started: Set<string>,
  sendOne: (item: OutboxItem) => Promise<void>,
): Promise<void> {
  const running = new Set<Promise<void>>();
  for (;;) {
    while (!isStopped(run) && queue.length > 0 && running.size < run.limit.current) {
      const item = queue.shift() as OutboxItem;
      started.add(item.id);
      const send: Promise<void> = sendOne(item).finally(() => running.delete(send));
      running.add(send);
    }
    const stopped = isStopped(run);
    if (running.size === 0 && (queue.length === 0 || stopped)) {
      return;
    }
    const more = stopped ? undefined : run.deps.moreWork?.();
    await Promise.race(more ? [...running, more] : [...running]);
    if (!isStopped(run)) {
      queue.splice(0, queue.length, ...(await due()));
    }
  }
}

/** A sign-out seen at any point is recorded, so the caller knows the run stopped and does not retry it. */
function isStopped(run: DrainRun): boolean {
  if (run.deps.shouldStop?.() === true) {
    run.stoppedBy ??= 'signed-out';
  }
  return run.stoppedBy !== null;
}

async function settle(run: DrainRun, item: OutboxItem, verdict: Verdict): Promise<void> {
  const { store } = run.deps;
  switch (verdict.kind) {
    case 'sent':
      await store.remove(item.id);
      run.limit.succeeded();
      run.sent++;
      return;
    case 'stop':
      run.stoppedBy = 'signed-out';
      return;
    case 'failed':
      await store.update({ ...item, state: 'failed', failure: verdict.code, attempts: item.attempts + 1 });
      run.failed++;
      return;
    case 'retry': {
      if (verdict.timedOut) {
        run.limit.timedOut();
      }
      const attempts = item.attempts + 1;
      await store.update({ ...item, attempts, nextAttemptAt: run.now() + backoffMs(attempts) });
    }
  }
}

/** A wake-up the page fires when it saves an item while a run is going. */
export class WorkNotifier {
  private release: () => void = () => undefined;
  private next = this.fresh();

  wait(): Promise<void> {
    return this.next;
  }

  notify(): void {
    this.release();
    this.next = this.fresh();
  }

  private fresh(): Promise<void> {
    return new Promise((resolve) => (this.release = resolve));
  }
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
