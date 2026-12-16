/** Mirrors the server's limits in JobPhoto.cs; the server re-checks every one. */
export const PHOTO_LIMITS = {
  maxBytes: 2 * 1024 * 1024,
  /** Over this, the next step of the ladder is tried (decision S3-2); 2 MB stays the hard limit. */
  targetBytes: Math.round(1.8 * 1024 * 1024),
  maxLongSide: 2560,
  previewLongSide: 480,
  maxPreviewBytes: 200 * 1024,
  maxPhotosPerJob: 60,
} as const;

/** Quality first, then size: a busy photo that is still over 2 MB at 0.62 is made smaller instead. */
export const ENCODE_LADDER: readonly { readonly longSide: number; readonly quality: number }[] = [
  { longSide: 2560, quality: 0.82 },
  { longSide: 2560, quality: 0.72 },
  { longSide: 2560, quality: 0.62 },
  { longSide: 2048, quality: 0.72 },
  { longSide: 1600, quality: 0.72 },
];

export const PREVIEW_LADDER: readonly number[] = [0.7, 0.5, 0.35];
