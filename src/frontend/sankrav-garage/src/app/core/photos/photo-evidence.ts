import type { ExifEvidence } from './exif';

export type PhotoKind = 'FuelGauge' | 'Outside' | 'Inside' | 'Damage' | 'Other';
export type PhotoTimeSource = 'File' | 'Device';
export type PhotoLocationSource = 'None' | 'File' | 'Device';
/** Where the file came from: the camera input (taken now) or the gallery (taken at any time). */
export type PhotoSource = 'camera' | 'gallery';

/** What the server stores as proof of when and where a photo was taken (stage 3 decision S3-1). */
export interface PhotoEvidence {
  readonly takenAt: string;
  readonly takenAtSource: PhotoTimeSource;
  readonly latitude: number | null;
  readonly longitude: number | null;
  readonly locationAccuracyM: number | null;
  readonly locationSource: PhotoLocationSource;
}

export interface DeviceFix {
  readonly latitude: number;
  readonly longitude: number;
  readonly accuracyM: number;
}

/** Earliest time the server accepts; an older camera clock is treated as unset. */
const EARLIEST = Date.UTC(2020, 0, 1);

/**
 * A file's own time is used only when it looks like this capture: within this window of the moment the
 * person tapped OK. Outside it (a gallery photo from last week), the phone's position now is not where
 * that photo was taken, so device location is not attached to it.
 */
export const SAME_CAPTURE_WINDOW_MS = 10 * 60 * 1000;

/**
 * File data wins when present, because it was written when the shutter fired. The phone's clock and
 * position fill in what the file lacks: iPhone browsers remove location from photos taken in the page.
 */
export function buildEvidence(
  exif: ExifEvidence,
  capturedAt: Date,
  fix: DeviceFix | null,
  source: PhotoSource = 'camera',
): PhotoEvidence {
  const fileTime = fileTimeOf(exif);
  const takenAt = fileTime ?? capturedAt;
  const base = { takenAt: takenAt.toISOString(), takenAtSource: fileTime ? 'File' : 'Device' } as const;

  if (exif.latitude !== null && exif.longitude !== null) {
    return {
      ...base,
      latitude: round(exif.latitude, 6),
      longitude: round(exif.longitude, 6),
      locationAccuracyM: exif.accuracyM === null ? null : round(exif.accuracyM, 1),
      locationSource: 'File',
    };
  }
  if (fix && wantsDeviceFix(exif, capturedAt, source)) {
    return {
      ...base,
      latitude: round(fix.latitude, 6),
      longitude: round(fix.longitude, 6),
      locationAccuracyM: Number.isFinite(fix.accuracyM) ? round(Math.min(Math.max(fix.accuracyM, 0), 100_000), 1) : null,
      locationSource: 'Device',
    };
  }
  return { ...base, latitude: null, longitude: null, locationAccuracyM: null, locationSource: 'None' };
}

/**
 * Whether the phone's position now says where this photo was taken. Not when the file has its own
 * location, and not when it was taken at another time. A gallery photo with no time of its own (HEIC or
 * PNG, or a JPEG whose data was stripped, for example by a chat app) may be from any day, so it gets none
 * (decision S3-9). A camera photo with no time of its own was taken just now.
 */
export function wantsDeviceFix(exif: ExifEvidence, capturedAt: Date, source: PhotoSource): boolean {
  if (exif.latitude !== null && exif.longitude !== null) {
    return false;
  }
  const fileTime = fileTimeOf(exif);
  if (!fileTime) {
    return source === 'camera';
  }
  return Math.abs(fileTime.getTime() - capturedAt.getTime()) <= SAME_CAPTURE_WINDOW_MS;
}

function fileTimeOf(exif: ExifEvidence): Date | null {
  return exif.takenAt && exif.takenAt.getTime() >= EARLIEST ? exif.takenAt : null;
}

function round(value: number, places: number): number {
  const factor = 10 ** places;
  return Math.round(value * factor) / factor;
}
