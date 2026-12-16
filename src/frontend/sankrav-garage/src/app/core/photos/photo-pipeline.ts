import { ENCODE_LADDER, PHOTO_LIMITS, PREVIEW_LADDER } from './photo-limits';

/** A decoded picture the encoder can draw; ImageBitmap in the worker, a fake in tests. */
export interface DecodedImage {
  readonly width: number;
  readonly height: number;
  close(): void;
}

export interface PipelineDeps<T extends DecodedImage> {
  decode(file: Blob): Promise<T>;
  encodeJpeg(image: T, width: number, height: number, quality: number): Promise<Blob>;
}

export interface CompressedPhoto {
  readonly photo: Uint8Array;
  readonly preview: Uint8Array;
  readonly width: number;
  readonly height: number;
  readonly sha256: string;
}

/** unsupported: the page is not a secure context (plain http on a LAN address), so hashing is unavailable. */
export type PipelineFailure = 'unreadable' | 'too-large' | 'unsupported';

export class PhotoPipelineError extends Error {
  constructor(readonly reason: PipelineFailure) {
    super(reason);
  }
}

export function fitWithin(width: number, height: number, longSide: number): { width: number; height: number } {
  const scale = Math.min(1, longSide / Math.max(width, height));
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) };
}

/**
 * Decodes once (orientation applied by the browser), encodes a 2,560 px JPEG that fits in 2 MB and a
 * 480 px preview, removes any metadata block the encoder wrote, and hashes the bytes that will be sent.
 * No third-party code: the browser's own decoder and encoder run off the main thread (decision S3-2).
 */
export async function compressPhoto<T extends DecodedImage>(file: Blob, deps: PipelineDeps<T>): Promise<CompressedPhoto> {
  let image: T;
  try {
    image = await deps.decode(file);
  } catch {
    throw new PhotoPipelineError('unreadable');
  }
  try {
    if (image.width < 1 || image.height < 1) {
      throw new PhotoPipelineError('unreadable');
    }
    const main = await encodeWithin(image, deps, ENCODE_LADDER, PHOTO_LIMITS.targetBytes, PHOTO_LIMITS.maxBytes);
    const previewSteps = PREVIEW_LADDER.map((quality) => ({ longSide: PHOTO_LIMITS.previewLongSide, quality }));
    const preview = await encodeWithin(
      image,
      deps,
      previewSteps,
      PHOTO_LIMITS.maxPreviewBytes,
      PHOTO_LIMITS.maxPreviewBytes,
    );
    return {
      photo: main.bytes,
      preview: preview.bytes,
      width: main.width,
      height: main.height,
      sha256: await sha256Hex(main.bytes),
    };
  } finally {
    image.close();
  }
}

async function encodeWithin<T extends DecodedImage>(
  image: T,
  deps: PipelineDeps<T>,
  steps: readonly { readonly longSide: number; readonly quality: number }[],
  targetBytes: number,
  maxBytes: number,
): Promise<{ bytes: Uint8Array; width: number; height: number }> {
  // The first step at or under the target wins; if none is, the smallest result under the hard limit.
  let fallback: { bytes: Uint8Array; width: number; height: number } | null = null;
  for (const step of steps) {
    const size = fitWithin(image.width, image.height, step.longSide);
    const blob = await deps.encodeJpeg(image, size.width, size.height, step.quality);
    if (blob.type !== 'image/jpeg') {
      throw new PhotoPipelineError('unreadable');
    }
    const bytes = stripJpegMetadata(new Uint8Array(await blob.arrayBuffer()));
    if (bytes.byteLength <= targetBytes) {
      return { bytes, ...size };
    }
    if (bytes.byteLength <= maxBytes && (!fallback || bytes.byteLength < fallback.bytes.byteLength)) {
      fallback = { bytes, ...size };
    }
  }
  if (fallback) {
    return fallback;
  }
  throw new PhotoPipelineError('too-large');
}

/** Removes EXIF/XMP (APP1) and IPTC (APP13) blocks; the server refuses photos that carry them. */
export function stripJpegMetadata(bytes: Uint8Array): Uint8Array {
  if (bytes.length < 4 || bytes[0] !== 0xff || bytes[1] !== 0xd8) {
    return bytes;
  }
  const keep: Uint8Array[] = [bytes.subarray(0, 2)];
  let at = 2;
  let removed = false;
  while (at + 4 <= bytes.length && bytes[at] === 0xff) {
    if (bytes[at + 1] === 0xff) {
      at++; // fill byte before a marker
      continue;
    }
    const marker = bytes[at + 1];
    if (marker === 0xda || marker === 0xd9) {
      break;
    }
    const length = (bytes[at + 2] << 8) | bytes[at + 3];
    const end = at + 2 + length;
    if (length < 2 || end > bytes.length) {
      return bytes;
    }
    if (marker === 0xe1 || marker === 0xed) {
      removed = true;
    } else {
      keep.push(bytes.subarray(at, end));
    }
    at = end;
  }
  if (!removed) {
    return bytes;
  }
  keep.push(bytes.subarray(at));
  const out = new Uint8Array(keep.reduce((sum, part) => sum + part.length, 0));
  let offset = 0;
  for (const part of keep) {
    out.set(part, offset);
    offset += part.length;
  }
  return out;
}

export async function sha256Hex(bytes: Uint8Array): Promise<string> {
  if (!globalThis.crypto?.subtle) {
    throw new PhotoPipelineError('unsupported');
  }
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes as Uint8Array<ArrayBuffer>));
  return Array.from(digest, (b) => b.toString(16).padStart(2, '0')).join('');
}
