/// <reference lib="webworker" />
import { EXIF_SCAN_BYTES, readExifEvidence } from './exif';
import { PhotoPipelineError, compressPhoto } from './photo-pipeline';
import type { PhotoWorkerRequest, PhotoWorkerResponse } from './photo-worker-protocol';

/**
 * Runs off the main thread so the camera screen stays responsive. The page sends one photo at a time
 * (decision S3-6): a 24 MP decode holds about 100 MB, and two at once can end the tab on a low-end phone.
 */
addEventListener('message', (event: MessageEvent<PhotoWorkerRequest>) => {
  void handle(event.data).then((response) => {
    const transfer = response.ok ? [response.result.photo.buffer, response.result.preview.buffer] : [];
    postMessage(response, transfer as Transferable[]);
  });
});

async function handle({ id, file }: PhotoWorkerRequest): Promise<PhotoWorkerResponse> {
  try {
    const exif = readExifEvidence(await file.slice(0, EXIF_SCAN_BYTES).arrayBuffer());
    const result = await compressPhoto(file, {
      decode: (blob) => createImageBitmap(blob, { imageOrientation: 'from-image' }),
      encodeJpeg: async (image, width, height, quality) => {
        const canvas = new OffscreenCanvas(width, height);
        const context = canvas.getContext('2d');
        if (!context) {
          throw new PhotoPipelineError('unreadable');
        }
        context.imageSmoothingQuality = 'high';
        context.drawImage(image, 0, 0, width, height);
        return canvas.convertToBlob({ type: 'image/jpeg', quality });
      },
    });
    return { id, ok: true, result, exif };
  } catch (error) {
    return { id, ok: false, reason: error instanceof PhotoPipelineError ? error.reason : 'unreadable' };
  }
}
