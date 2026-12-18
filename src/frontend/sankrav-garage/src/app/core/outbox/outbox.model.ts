import type { PhotoEvidence, PhotoKind } from '../photos/photo-evidence';

/** Uploading is not stored: an app closed mid-send leaves the item Waiting, and sending again is safe. */
export type OutboxState = 'waiting' | 'failed' | 'draft';

export function isIntakeTarget(id: string): boolean {
  return id.startsWith('intake:');
}

interface OutboxBase {
  readonly id: string;
  /** userId:workshopId. Another person, or another workshop, never sees or sends the item. */
  readonly owner: string;
  readonly userId: string;
  readonly workshopId: string;
  readonly jobId: string;
  readonly createdAt: number;
  readonly state: OutboxState;
  readonly attempts: number;
  readonly nextAttemptAt: number;
  /** Error code when Failed, for example Photo.LimitReached. */
  readonly failure: string | null;
}

export interface PhotoOutboxItem extends OutboxBase {
  readonly kind: 'photo';
  readonly photoKind: PhotoKind;
  readonly sha256: string;
  readonly width: number;
  readonly height: number;
  readonly bytes: number;
  readonly evidence: PhotoEvidence;
}

export interface NoteOutboxItem extends OutboxBase {
  readonly kind: 'note';
  readonly body: string;
}

export type OutboxItem = PhotoOutboxItem | NoteOutboxItem;

export interface OutboxFiles {
  readonly photo: ArrayBuffer;
  readonly preview: ArrayBuffer;
}

export function ownerKey(userId: string, workshopId: string): string {
  return `${userId}:${workshopId}`;
}

/** Background Sync tag registered while "remember me" items wait (Android). */
export const OUTBOX_SYNC_TAG = 'garage-photo-upload';

export function itemLockName(id: string): string {
  return `garage.outbox:${id}`;
}

export function refreshLockName(userId: string): string {
  return `garage.auth.refresh:${userId}`;
}
