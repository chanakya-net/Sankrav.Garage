import type { ExifEvidence } from './exif';
import type { CompressedPhoto, PipelineFailure } from './photo-pipeline';

export interface PhotoWorkerRequest {
  readonly id: number;
  readonly file: Blob;
}

export type PhotoWorkerResponse =
  | { readonly id: number; readonly ok: true; readonly result: CompressedPhoto; readonly exif: ExifEvidence }
  | { readonly id: number; readonly ok: false; readonly reason: PipelineFailure };
