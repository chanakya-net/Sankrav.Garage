import type { PhotoKind, PhotoLocationSource, PhotoTimeSource } from '../photos/photo-evidence';

/** GET /api/jobs/{jobId}/photos. Links are short-lived read links straight to private storage. */
export interface JobPhotoDto {
  readonly id: string;
  readonly jobId: string;
  readonly kind: PhotoKind;
  readonly width: number;
  readonly height: number;
  readonly bytes: number;
  readonly takenAt: string;
  readonly takenAtSource: PhotoTimeSource;
  readonly latitude: number | null;
  readonly longitude: number | null;
  readonly locationAccuracyM: number | null;
  readonly locationSource: PhotoLocationSource;
  readonly uploadedAt: string;
  readonly phoneClockLooksWrong: boolean;
  readonly memberId: string;
  readonly takenByName: string;
  readonly viewUrl: string;
  readonly previewUrl: string;
  readonly linksExpireAt: string;
}
