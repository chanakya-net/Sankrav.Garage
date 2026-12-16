import { Injectable, signal } from '@angular/core';
import { buildEvidence, type DeviceFix, type PhotoEvidence } from './photo-evidence';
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

/** How long a capture waits for a position before the photo is kept without one. */
const LOCATION_TIMEOUT_MS = 10_000;
/** A fix this recent is reused, so a run of photos asks the GPS once. */
const LOCATION_MAX_AGE_MS = 60_000;

/**
 * Turns a camera file into the upload: compressed in a Web Worker, one at a time, while the phone's
 * position is fetched in parallel. Call `capture` the moment the person taps OK (decision S3-6).
 */
@Injectable({ providedIn: 'root' })
export class PhotoProcessor {
  private worker: Worker | null = null;
  private nextId = 1;
  private readonly pending = new Map<number, (response: PhotoWorkerResponse) => void>();
  private queue: Promise<unknown> = Promise.resolve();
  private readonly denied = signal(false);

  /** The person refused location this session: photos are kept without it and we do not ask again. */
  readonly locationDenied = this.denied.asReadonly();

  /** Starts the location lookup at once and the compression as soon as the one before it ends. */
  capture(file: Blob, capturedAt = new Date()): Promise<ProcessedPhoto> {
    const fix = this.denied() ? Promise.resolve(null) : currentFix(undefined, () => this.denied.set(true));
    const job = this.queue.then(() => this.compress(file));
    this.queue = job.catch(() => undefined);
    return job.then(async (response) => {
      if (!response.ok) {
        throw new PhotoPipelineError(response.reason);
      }
      const { photo, preview, width, height, sha256 } = response.result;
      return {
        photo: new Blob([photo as Uint8Array<ArrayBuffer>], { type: 'image/jpeg' }),
        preview: new Blob([preview as Uint8Array<ArrayBuffer>], { type: 'image/jpeg' }),
        width,
        height,
        sha256,
        evidence: buildEvidence(response.exif, capturedAt, await fix),
      };
    });
  }

  /**
   * Loads the worker before the first photo. Without the service worker cache (first visit, development)
   * a worker first started with no network cannot load its script, and the photo would be lost as unreadable.
   */
  warm(): void {
    if (typeof Worker !== 'undefined') {
      this.ensureWorker();
    }
  }

  private compress(file: Blob): Promise<PhotoWorkerResponse> {
    const worker = this.ensureWorker();
    const id = this.nextId++;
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
