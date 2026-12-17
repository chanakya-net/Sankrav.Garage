import { DestroyRef, computed, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { firstValueFrom, pipe, switchMap, tap } from 'rxjs';
import type { JobPhotoDto } from '../../../core/api/photos.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { OutboxService } from '../../../core/outbox/outbox.service';
import { PhotoService } from '../../../core/photos/photo.service';

interface JobPhotosState {
  readonly jobId: string | null;
  readonly photos: readonly JobPhotoDto[];
  readonly loading: boolean;
  readonly error: string | null;
  readonly removing: boolean;
}

const initialState: JobPhotosState = { jobId: null, photos: [], loading: false, error: null, removing: false };

/** Links are asked for again this long before they expire, so a photo on screen never breaks. */
const RENEW_BEFORE_MS = 30_000;
/** A broken image asks for new links at most this often. */
const RELOAD_THROTTLE_MS = 10_000;

/** Saved photos of one job. Photos still on the phone come from OutboxService. */
export const JobPhotosStore = signalStore(
  withState(initialState),
  withProps(() => ({
    _api: inject(PhotoService),
    _outbox: inject(OutboxService),
    _transloco: inject(TranslocoService),
    _renewTimer: { id: null as ReturnType<typeof setTimeout> | null, lastReload: 0 },
  })),
  withComputed(({ photos }) => ({
    count: computed(() => photos().length),
  })),
  withMethods((store) => {
    const scheduleRenewal = (photos: readonly JobPhotoDto[]) => {
      if (store._renewTimer.id !== null) {
        clearTimeout(store._renewTimer.id);
        store._renewTimer.id = null;
      }
      if (photos.length === 0) {
        return;
      }
      const expires = Math.min(...photos.map((p) => Date.parse(p.linksExpireAt)));
      store._renewTimer.id = setTimeout(() => load(store.jobId() ?? ''), Math.max(5_000, expires - Date.now() - RENEW_BEFORE_MS));
    };
    /** switchMap: a newer load replaces an older one. */
    const load = rxMethod<string>(
      pipe(
        tap((jobId) => {
          store._renewTimer.lastReload = Date.now();
          patchState(store, jobId === store.jobId() ? { loading: true } : { ...initialState, jobId, loading: true });
        }),
        switchMap((jobId) =>
          store._api.list(jobId).pipe(
            tapResponse({
              next: (photos) => {
                patchState(store, { photos, loading: false, error: null });
                scheduleRenewal(photos);
              },
              error: (err: unknown) =>
                patchState(store, { loading: false, error: extractProblemMessage(err, store._transloco) }),
            }),
          ),
        ),
      ),
    );
    return {
      load,
      /** An image failed to load: most likely its link expired while the phone slept. */
      linkBroken(): void {
        const jobId = store.jobId();
        if (jobId && Date.now() - store._renewTimer.lastReload > RELOAD_THROTTLE_MS) {
          load(jobId);
        }
      },
      async remove(photoId: string): Promise<boolean> {
        const jobId = store.jobId();
        if (!jobId || store.removing()) {
          return false;
        }
        patchState(store, { removing: true, error: null });
        try {
          await firstValueFrom(store._api.remove(jobId, photoId));
          patchState(store, (s) => ({ removing: false, photos: s.photos.filter((p) => p.id !== photoId) }));
          return true;
        } catch (err: unknown) {
          patchState(store, { removing: false, error: extractProblemMessage(err, store._transloco) });
          return false;
        }
      },
      _scheduleRenewal: scheduleRenewal,
      _clearTimer(): void {
        if (store._renewTimer.id !== null) {
          clearTimeout(store._renewTimer.id);
        }
      },
    };
  }),
  withHooks({
    onInit(store) {
      // A photo sent from this phone shows as saved at once, without waiting for a reload.
      store._outbox.sent$.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(({ item, body }) => {
        const dto = body as JobPhotoDto | null;
        if (item.kind === 'photo' && item.jobId === store.jobId() && dto?.id) {
          patchState(store, (s) => ({ photos: [...s.photos.filter((p) => p.id !== dto.id), dto] }));
          // A new job's list was empty, so no renewal was set; the new photo's links expire too.
          store._scheduleRenewal(store.photos());
        }
      });
    },
    onDestroy(store) {
      store._clearTimer();
    },
  }),
);
