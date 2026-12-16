import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type { JobPhotoDto } from '../api/photos.contracts';

/** Reading and removing saved photos. Uploads go through the outbox, never from here. */
@Injectable({ providedIn: 'root' })
export class PhotoService {
  private readonly http = inject(HttpClient);

  list(jobId: string): Observable<readonly JobPhotoDto[]> {
    return this.http.get<readonly JobPhotoDto[]>(`/api/jobs/${jobId}/photos`);
  }

  remove(jobId: string, photoId: string): Observable<void> {
    return this.http.delete<void>(`/api/jobs/${jobId}/photos/${photoId}`);
  }
}

/** A map link for the recorded position; opens the phone's map app. */
export function mapLink(latitude: number, longitude: number): string {
  return `https://www.google.com/maps/search/?api=1&query=${latitude},${longitude}`;
}
