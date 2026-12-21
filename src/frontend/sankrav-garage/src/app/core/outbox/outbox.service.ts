import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, InjectionToken, computed, effect, inject, signal, untracked } from '@angular/core';
import { Subject, TimeoutError, firstValueFrom, timeout } from 'rxjs';
import { isSharedPhone } from '../auth/shared-phone';
import { AuthService } from '../auth/auth.service';
import { newClientId } from '../jobs/job.service';
import type { PhotoKind, PhotoSource } from '../photos/photo-evidence';
import { type PipelineFailure, PhotoPipelineError } from '../photos/photo-pipeline';
import { PhotoProcessor } from '../photos/photo-processor.service';
import { finishIntakePhotos } from './intake-photos';
import { isIntakeTarget, OUTBOX_SYNC_TAG, type OutboxItem, ownerKey } from './outbox.model';
import {
  type DrainResult,
  type ItemLock,
  type NetworkHints,
  type OutboxTransport,
  type SendResult,
  WorkNotifier,
  drainOutbox,
  photoForm,
  sendPath,
  sendTimeoutMs,
} from './outbox-sender';
import { type OutboxStore, indexedDbOutbox } from './outbox.store';
import { withMemoryFallback } from './memory-fallback.store';

export const OUTBOX_STORE = new InjectionToken<OutboxStore>('OUTBOX_STORE', {
  providedIn: 'root',
  factory: () => indexedDbOutbox,
});

export const OUTBOX_ITEM_LOCK = new InjectionToken<ItemLock>('OUTBOX_ITEM_LOCK', {
  providedIn: 'root',
  factory: () => (name, work) => {
    const locks = globalThis.navigator?.locks;
    return locks
      ? locks.request(name, { ifAvailable: true }, (lock) => (lock ? work() : Promise.resolve('busy' as const)))
      : work();
  },
});

export interface PreparingPhoto {
  readonly id: string;
  readonly jobId: string;
  readonly photoKind: PhotoKind;
}

/** 'saved' once the photo is safely on the phone; otherwise why it could not be prepared. */
export type AddPhotoOutcome = 'saved' | 'signed-out' | 'storage' | PipelineFailure;

export interface SentItem {
  readonly item: OutboxItem;
  readonly body: unknown;
}

/**
 * The app-wide uploader (decision S3-4). It is not part of any screen: photos and notes keep sending while
 * the person moves on. Items are saved on the phone before the first try, keyed by person and workshop,
 * and sent 2–3 at a time. It starts again on online, visibilitychange and pageshow.
 */
@Injectable({ providedIn: 'root' })
export class OutboxService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly processor = inject(PhotoProcessor);
  private readonly lock = inject(OUTBOX_ITEM_LOCK);
  private readonly storageRefused = signal(false);
  private readonly store = withMemoryFallback(inject(OUTBOX_STORE), () => this.storageRefused.set(true));

  private readonly itemsSignal = signal<readonly OutboxItem[]>([]);
  private readonly preparingSignal = signal<readonly PreparingPhoto[]>([]);
  private readonly sendingSignal = signal<ReadonlySet<string>>(new Set());
  private readonly sentSubject = new Subject<SentItem>();
  private draining: Promise<void> | null = null;
  private readonly moreWork = new WorkNotifier();
  private pendingKick: { force: boolean } | null = null;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private persistAsked = false;
  private readonly onlineSignal = signal(globalThis.navigator?.onLine ?? true);

  /** The signed-in person's items in the active workshop, oldest first. */
  readonly items = computed(() => this.itemsSignal().filter((item) => item.state !== 'draft'));
  readonly preparing = computed(() => this.preparingSignal().filter((item) => !isIntakeTarget(item.jobId)));
  readonly sending = this.sendingSignal.asReadonly();
  readonly sent$ = this.sentSubject.asObservable();
  readonly online = this.onlineSignal.asReadonly();
  /** True after the phone refused to store an item; it is held in memory until sent. */
  readonly storageWasRefused = this.storageRefused.asReadonly();
  readonly waitingCount = computed(
    () => this.preparing().length + this.itemsSignal().filter((item) => item.state === 'waiting').length,
  );
  readonly failedCount = computed(() => this.itemsSignal().filter((item) => item.state === 'failed').length);
  /** No Background Sync (every iPhone browser): uploads continue only while the app is open. */
  readonly needsAppOpen = typeof globalThis.SyncManager === 'undefined';

  private readonly owner = computed(() => {
    const userId = this.auth.user()?.id;
    const workshopId = this.auth.activeWorkshopId();
    return userId && workshopId ? ownerKey(userId, workshopId) : null;
  });

  constructor() {
    let previous: string | null = null;
    effect(() => {
      const owner = this.owner();
      untracked(() => {
        this.itemsSignal.set([]);
        this.preparingSignal.set([]);
        if (previous !== owner && isSharedPhone()) this.store.clearMemory();
        previous = owner;
        if (owner) {
          void this.refresh().then(() => {
            this.kick(true);
            this.registerIfWaiting();
          });
        }
      });
    });
    const wake = () => {
      this.onlineSignal.set(globalThis.navigator?.onLine ?? true);
      this.kick(true);
    };
    const offline = () => this.onlineSignal.set(false);
    const onVisible = () => {
      if (globalThis.document?.visibilityState === 'visible') {
        this.kick(true);
      }
    };
    globalThis.addEventListener?.('online', wake);
    globalThis.addEventListener?.('offline', offline);
    globalThis.addEventListener?.('pageshow', wake);
    globalThis.document?.addEventListener('visibilitychange', onVisible);
    inject(DestroyRef).onDestroy(() => {
      globalThis.removeEventListener?.('online', wake);
      globalThis.removeEventListener?.('offline', offline);
      globalThis.removeEventListener?.('pageshow', wake);
      globalThis.document?.removeEventListener('visibilitychange', onVisible);
      this.clearTimer();
    });
  }

  preparingFor(jobId: string): readonly PreparingPhoto[] {
    return this.preparingSignal().filter((item) => item.jobId === jobId);
  }

  async finishDraft(owner: string, target: string, jobId?: string): Promise<void> {
    await finishIntakePhotos(owner, target, jobId);
    await this.refresh();
    if (jobId) {
      void this.registerBackgroundSync();
      this.kick();
    }
  }

  forJob(jobId: string): readonly OutboxItem[] {
    return this.itemsSignal().filter((item) => item.jobId === jobId);
  }

  /**
   * Called the moment the camera returns a photo. Shown as Preparing at once; saved as Waiting once
   * compressed; sent as soon as a slot is free.
   */
  async addPhoto(
    jobId: string,
    photoKind: PhotoKind,
    file: Blob,
    capturedAt = new Date(),
    source: PhotoSource = 'camera',
  ): Promise<AddPhotoOutcome> {
    const session = this.auth.session();
    const workshopId = session?.activeWorkshop?.workshopId;
    if (!session || !workshopId) {
      return 'signed-out';
    }
    const id = newClientId();
    this.preparingSignal.update((list) => [...list, { id, jobId, photoKind }]);
    let storing = false;
    try {
      const processed = await this.processor.capture(file, capturedAt, source);
      const [photo, preview] = await Promise.all([processed.photo.arrayBuffer(), processed.preview.arrayBuffer()]);
      const draft = isIntakeTarget(jobId);
      if (this.owner() !== ownerKey(session.user.id, workshopId)) return 'signed-out';
      // A draft has no server copy. Fail visibly if it cannot be stored durably.
      storing = true;
      await (draft ? indexedDbOutbox : this.store).add(
        {
          ...this.base(id, session.user.id, workshopId, jobId),
          kind: 'photo',
          state: draft ? 'draft' : 'waiting',
          photoKind,
          sha256: processed.sha256,
          width: processed.width,
          height: processed.height,
          bytes: photo.byteLength,
          evidence: processed.evidence,
        },
        { photo, preview },
      );
      this.askForLastingStorage();
      if (!draft) void this.registerBackgroundSync();
      return 'saved';
    } catch (error: unknown) {
      if (storing) return 'storage';
      return error instanceof PhotoPipelineError ? error.reason : 'unreadable';
    } finally {
      this.preparingSignal.update((list) => list.filter((p) => p.id !== id));
      await this.refresh();
      this.kick();
    }
  }

  /** Notes go through the same queue; `noteId` is made once per note so a retry never adds a second one. */
  async addNote(jobId: string, noteId: string, body: string): Promise<boolean> {
    const session = this.auth.session();
    const workshopId = session?.activeWorkshop?.workshopId;
    if (!session || !workshopId) {
      return false;
    }
    if (!(await this.store.get(noteId))) {
      if (this.owner() !== ownerKey(session.user.id, workshopId)) return false;
      await this.store.add({ ...this.base(noteId, session.user.id, workshopId, jobId), kind: 'note', body }, null);
    }
    void this.registerBackgroundSync();
    await this.refresh();
    this.kick();
    return true;
  }

  /** The compressed preview of a photo still on the phone, for its tile. */
  async previewBlob(id: string): Promise<Blob | null> {
    const files = await this.store.files(id);
    return files ? new Blob([files.preview], { type: 'image/jpeg' }) : null;
  }

  async retry(id: string): Promise<void> {
    const item = await this.store.get(id);
    if (item && item.state !== 'draft') {
      await this.store.update({ ...item, state: 'waiting', failure: null, nextAttemptAt: 0 });
      void this.registerBackgroundSync();
      await this.refresh();
      this.kick(true);
    }
  }

  async discard(id: string): Promise<void> {
    await this.store.remove(id);
    await this.refresh();
  }

  /**
   * For the sign-out warning: everything this person still has on the phone, in any workshop, including
   * photos still being compressed (they are saved for this person once ready).
   */
  async pendingForUser(userId: string): Promise<number> {
    const preparing = this.auth.user()?.id === userId ? this.preparingSignal().length : 0;
    return preparing + (await this.store.countByUser(userId));
  }

  /** Starts a run now, or right after the current one. `force` ignores back-off. */
  kick(force = false): void {
    if (this.draining) {
      this.pendingKick = { force: force || (this.pendingKick?.force ?? false) };
      this.moreWork.notify();
      return;
    }
    const owner = this.owner();
    if (!owner || globalThis.navigator?.onLine === false) {
      return;
    }
    this.clearTimer();
    this.draining = drainOutbox(
      owner,
      {
        store: this.store,
        transport: this.transport(),
        lock: this.lock,
        network: networkHints,
        shouldStop: () => this.owner() !== owner,
        onSent: (item, body) => this.sentSubject.next({ item, body }),
        onChange: () => void this.refresh(),
        moreWork: () => this.moreWork.wait(),
      },
      force,
    )
      .then((result) => this.afterRun(result))
      .catch(() => undefined)
      .finally(() => {
        this.draining = null;
        const next = this.pendingKick;
        this.pendingKick = null;
        if (next) {
          this.kick(next.force);
        }
      });
  }

  private async afterRun(result: DrainResult): Promise<void> {
    await this.refresh();
    const waiting = this.itemsSignal().filter((item) => item.state === 'waiting');
    if (waiting.length === 0 || result.stoppedBy) {
      return;
    }
    const due = Math.min(...waiting.map((item) => item.nextAttemptAt));
    this.retryTimer = setTimeout(() => this.kick(), Math.max(1_000, due - Date.now()));
  }

  /** At start-up: items left from an earlier visit need the background run too. */
  private registerIfWaiting(): void {
    if (this.itemsSignal().some((item) => item.state === 'waiting')) {
      void this.registerBackgroundSync();
    }
  }

  private async refresh(): Promise<void> {
    const owner = this.owner();
    const items = owner ? await this.store.list(owner) : [];
    if (this.owner() === owner) {
      this.itemsSignal.set(items);
    }
  }

  private transport(): OutboxTransport {
    return {
      send: async (item, files) => {
        this.sendingSignal.update((set) => new Set(set).add(item.id));
        try {
          return await this.sendOverHttp(item, files);
        } finally {
          this.sendingSignal.update((set) => {
            const next = new Set(set);
            next.delete(item.id);
            return next;
          });
        }
      },
    };
  }

  /** Through HttpClient, so the auth interceptor adds the token, ngsw-bypass and the one refresh on 401. */
  private async sendOverHttp(item: OutboxItem, files: Parameters<OutboxTransport['send']>[1]): Promise<SendResult> {
    const { method, url } = sendPath(item);
    const body = item.kind === 'photo' && files ? photoForm(item, files) : { noteId: item.id, body: item.kind === 'note' ? item.body : '' };
    try {
      const response = await firstValueFrom(
        this.http.request(method, url, { body, observe: 'response' }).pipe(timeout(sendTimeoutMs(item))),
      );
      return { status: response.status, body: response.body };
    } catch (err: unknown) {
      if (err instanceof TimeoutError) {
        return { status: 0, reason: 'timeout' };
      }
      if (err instanceof HttpErrorResponse && err.status !== 0) {
        return { status: err.status, body: err.error as unknown };
      }
      return { status: 0, reason: 'network' };
    }
  }

  /** Android only, and only for "remember me": the service worker can then send after the app closes. */
  private async registerBackgroundSync(): Promise<void> {
    if (this.needsAppOpen || !this.auth.session()?.rememberMe) {
      return;
    }
    try {
      type WithSync = ServiceWorkerRegistration & { sync?: { register(tag: string): Promise<void> } };
      const registration: WithSync | undefined = await globalThis.navigator?.serviceWorker?.getRegistration();
      await registration?.sync?.register(OUTBOX_SYNC_TAG);
    } catch {
      // No service worker (development) or the browser refused; the page keeps sending while open.
    }
  }

  /** Asks the browser not to clear the queue when space runs low (iPhone clears unused sites after 7 days). */
  private askForLastingStorage(): void {
    if (this.persistAsked) {
      return;
    }
    this.persistAsked = true;
    void globalThis.navigator?.storage?.persist?.().catch(() => false);
  }

  private base(id: string, userId: string, workshopId: string, jobId: string) {
    return {
      id,
      owner: ownerKey(userId, workshopId),
      userId,
      workshopId,
      jobId,
      createdAt: Date.now(),
      state: 'waiting' as const,
      attempts: 0,
      nextAttemptAt: 0,
      failure: null,
    };
  }

  private clearTimer(): void {
    if (this.retryTimer !== null) {
      clearTimeout(this.retryTimer);
      this.retryTimer = null;
    }
  }
}

function networkHints(): NetworkHints | undefined {
  return (globalThis.navigator as (Navigator & { connection?: NetworkHints }) | undefined)?.connection;
}

declare global {
  // Background Sync is not in TypeScript's DOM library.
  var SyncManager: unknown;
}
