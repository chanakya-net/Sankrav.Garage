import { Injectable, signal } from '@angular/core';
import { type DeviceFix, type PhotoEvidence, type PhotoSource, buildEvidence, wantsDeviceFix } from './photo-evidence';
import { PhotoPipelineError } from './photo-pipeline';
import type { PhotoWorkerRequest, PhotoWorkerResponse } from './photo-worker-protocol';

export interface ProcessedPhoto {
  readonly photo: Blob;
  readonly preview: Blob;
  readonly width: number;
  readonly height: number;
  readonly sha256: string;
  readonly evidence: PhotoEvidence;
}

/** The longest a photo waits for a position, counted from the tap; then it is saved without one. */
const LOCATION_TIMEOUT_MS = 10_000;
/** A fix this recent is reused, so a run of photos asks the GPS once. */
const LOCATION_MAX_AGE_MS = 60_000;

/**
 * Turns a camera file into the upload: compressed in a Web Worker, one at a time. While the photo screen is
 * open a location watch keeps a recent fix, so a photo normally takes it at once and is saved without
 * waiting for the GPS (plan 3.4). Call `capture` the moment the person taps OK (decision S3-6).
 */
@Injectable({ providedIn: 'root' })
export class PhotoProcessor {
  private worker: Worker | null = null;
  private nextId = 1;
  private readonly pending = new Map<number, (response: PhotoWorkerResponse) => void>();
  private queue: Promise<unknown> = Promise.resolve();
  private readonly denied = signal(false);
  private watchId: number | null = null;
  private watchers = 0;
  private latest: { fix: DeviceFix; at: number } | null = null;
  private readonly fixWaiters = new Set<(fix: DeviceFix | null) => void>();
  /** The photo screen closed while photos were waiting for a fix: stop once they have it (or time out). */
  private stopWhenIdle = false;
  /** Photos between the tap and their location decision; the watch is kept while any are in flight. */
  private inFlight = 0;
  /** The geolocation the watch runs on, so a deferred stop clears the same watch. */
  private watchGeo: Geolocation | undefined;

  /** The person refused location this session: photos are kept without it and we do not ask again. */
  readonly locationDenied = this.denied.asReadonly();

  /** The photo screen opened: keep a recent position ready. Paired with `stopLocation`. */
  startLocation(geolocation: Geolocation | undefined = globalThis.navigator?.geolocation): void {
    this.watchers++;
    this.stopWhenIdle = false;
    if (this.watchId !== null || !geolocation || this.denied()) {
      return;
    }
    this.watchGeo = geolocation;
    this.watchId = geolocation.watchPosition(
      ({ coords }) => {
        const fix = { latitude: coords.latitude, longitude: coords.longitude, accuracyM: coords.accuracy };
        this.latest = { fix, at: Date.now() };
        this.fixWaiters.forEach((resolve) => resolve(fix));
        this.fixWaiters.clear();
      },
      (error) => {
        if (error?.code === 1) {
          this.denied.set(true);
          this.stopWatch(geolocation);
          // Refused: photos waiting for a fix are saved at once without a position.
          this.fixWaiters.forEach((resolve) => resolve(null));
          this.fixWaiters.clear();
        }
      },
      { enableHighAccuracy: true, maximumAge: LOCATION_MAX_AGE_MS },
    );
  }

  stopLocation(geolocation: Geolocation | undefined = globalThis.navigator?.geolocation): void {
    this.watchers = Math.max(0, this.watchers - 1);
    if (this.watchers > 0) {
      return;
    }
    if (this.inFlight > 0) {
      // Someone took a photo and left at once (even before it finished compressing): keep looking until
      // it has its fix, so its location is not lost.
      this.stopWhenIdle = true;
      return;
    }
    this.stopWatch(geolocation);
  }

  /** Compression starts as soon as the one before it ends; the position is looked up only if needed. */
  capture(file: Blob, capturedAt = new Date(), source: PhotoSource = 'camera'): Promise<ProcessedPhoto> {
    const deadline = Date.now() + LOCATION_TIMEOUT_MS;
    // Without a watch (no photo screen open), start a one-off lookup now so it runs beside compression.
    const oneOff = this.watchId === null && !this.denied() ? currentFix(undefined, () => this.denied.set(true)) : null;
    const job = this.queue.then(() => this.compress(file));
    this.queue = job.catch(() => undefined);
    this.inFlight++;
    return job.then(async (response) => {
      if (!response.ok) {
        throw new PhotoPipelineError(response.reason);
      }
      const { photo, preview, width, height, sha256 } = response.result;
      const needsFix = wantsDeviceFix(response.exif, capturedAt, source);
      const fix = needsFix ? await (oneOff ?? this.fixBy(deadline)) : null;
      return {
        photo: new Blob([photo as Uint8Array<ArrayBuffer>], { type: 'image/jpeg' }),
        preview: new Blob([preview as Uint8Array<ArrayBuffer>], { type: 'image/jpeg' }),
        width,
        height,
        sha256,
        evidence: buildEvidence(response.exif, capturedAt, fix, source),
      };
    }).finally(() => this.settled());
  }

  /** A photo has its location decision; stop a watch the closed screen left running for it. */
  private settled(): void {
    this.inFlight--;
    if (this.stopWhenIdle && this.inFlight === 0 && this.watchers === 0) {
      this.stopWhenIdle = false;
      this.stopWatch(this.watchGeo);
    }
  }

  /** The watched fix if it is recent, else the next one, but never past the deadline. */
  private fixBy(deadline: number): Promise<DeviceFix | null> {
    if (this.latest && Date.now() - this.latest.at <= LOCATION_MAX_AGE_MS) {
      return Promise.resolve(this.latest.fix);
    }
    const wait = deadline - Date.now();
    if (this.denied() || this.watchId === null || wait <= 0) {
      return Promise.resolve(null);
    }
    return new Promise((resolve) => {
      const done = (fix: DeviceFix | null) => {
        clearTimeout(timer);
        this.fixWaiters.delete(done);
        resolve(fix);
      };
      const timer = setTimeout(() => done(null), wait);
      this.fixWaiters.add(done);
    });
  }

  private stopWatch(geolocation: Geolocation | undefined): void {
    if (this.watchId !== null) {
      geolocation?.clearWatch(this.watchId);
      this.watchId = null;
    }
  }

  /**
   * Loads the worker before the first photo. Without the service worker cache (first visit, development)
   * a worker first started with no network cannot load its script, and the photo would be lost as unreadable.
   */
  warm(): void {
    if (canCompressInWorker()) {
      this.ensureWorker();
    }
  }

  private compress(file: Blob): Promise<PhotoWorkerResponse> {
    const id = this.nextId++;
    if (!canCompressInWorker()) {
      // Loaded only on the few phones that need it, to keep it out of the start-up download.
      return import('./photo-main-thread').then(({ compressOnMainThread }) => compressOnMainThread(id, file));
    }
    const worker = this.ensureWorker();
    return new Promise((resolve) => {
      this.pending.set(id, resolve);
      worker.postMessage({ id, file } satisfies PhotoWorkerRequest);
    });
  }

  private ensureWorker(): Worker {
    if (!this.worker) {
      const worker = new Worker(new URL('./photo.worker', import.meta.url), { type: 'module' });
      worker.addEventListener('message', (event: MessageEvent<PhotoWorkerResponse>) => {
        this.pending.get(event.data.id)?.(event.data);
        this.pending.delete(event.data.id);
      });
      worker.addEventListener('error', () => this.failAll());
      this.worker = worker;
    }
    return this.worker;
  }

  /** A crashed worker (out of memory on a big photo) fails what it held; the next capture starts a new one. */
  private failAll(): void {
    this.worker?.terminate();
    this.worker = null;
    for (const [id, resolve] of this.pending) {
      resolve({ id, ok: false, reason: 'unreadable' });
    }
    this.pending.clear();
  }
}

/** The worker needs OffscreenCanvas (Safari before 16.4 has none); those phones compress on the page. */
function canCompressInWorker(): boolean {
  return typeof Worker !== 'undefined' && typeof OffscreenCanvas !== 'undefined';
}

/** Never rejects: a refused permission, no GPS or a timeout all mean "no device location". */
export function currentFix(
  geolocation: Geolocation | undefined = globalThis.navigator?.geolocation,
  onDenied?: () => void,
): Promise<DeviceFix | null> {
  if (!geolocation) {
    return Promise.resolve(null);
  }
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve(null), LOCATION_TIMEOUT_MS + 1_000);
    geolocation.getCurrentPosition(
      ({ coords }) => {
        clearTimeout(timer);
        resolve({ latitude: coords.latitude, longitude: coords.longitude, accuracyM: coords.accuracy });
      },
      (error) => {
        clearTimeout(timer);
        if (error?.code === 1) {
          onDenied?.();
        }
        resolve(null);
      },
      { enableHighAccuracy: true, timeout: LOCATION_TIMEOUT_MS, maximumAge: LOCATION_MAX_AGE_MS },
    );
  });
}
