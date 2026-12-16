import { EXIF_SCAN_BYTES, readExifEvidence } from './exif';
import { PhotoPipelineError, compressPhoto } from './photo-pipeline';
import type { PhotoWorkerResponse } from './photo-worker-protocol';

/**
 * The same pipeline with a plain <canvas> on the main thread. The screen can pause for a moment per
 * photo, which is why it is only the fallback (plan 3.4).
 */
export async function compressOnMainThread(id: number, file: Blob): Promise<PhotoWorkerResponse> {
  try {
    if (typeof createImageBitmap !== 'function') {
      throw new PhotoPipelineError('unsupported');
    }
    const exif = readExifEvidence(await file.slice(0, EXIF_SCAN_BYTES).arrayBuffer());
    const result = await compressPhoto(file, {
      decode: (blob) => createImageBitmap(blob, { imageOrientation: 'from-image' }),
      encodeJpeg: (image, width, height, quality) => {
        const canvas = document.createElement('canvas');
        canvas.width = width;
        canvas.height = height;
        const context = canvas.getContext('2d');
        if (!context) {
          throw new PhotoPipelineError('unreadable');
        }
        context.imageSmoothingQuality = 'high';
        context.drawImage(image, 0, 0, width, height);
        return new Promise<Blob>((resolve, reject) =>
          canvas.toBlob(
            (blob) => {
              canvas.width = 0;
              canvas.height = 0;
              if (blob) {
                resolve(blob);
              } else {
                reject(new PhotoPipelineError('unreadable'));
              }
            },
            'image/jpeg',
            quality,
          ),
        );
      },
    });
    return { id, ok: true, result, exif };
  } catch (error) {
    return { id, ok: false, reason: error instanceof PhotoPipelineError ? error.reason : 'unreadable' };
  }
}
