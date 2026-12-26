import { HttpErrorResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { EMPTY, catchError, firstValueFrom, forkJoin, of, pipe, switchMap, tap } from 'rxjs';
import type {
  CreateDocumentLinkRequest,
  CreatedDocumentLinkDto,
  DocumentPreviewDto,
  DocumentShareChannel,
  DocumentVersionDto,
  WorkshopDocumentSettingsDto,
} from '../../../core/api/documents.contracts';
import type { JobPhotoDto } from '../../../core/api/photos.contracts';
import { extractProblemCode, extractProblemMessage } from '../../../core/api/problem-error';
import { DocumentService } from '../../../core/documents/document.service';
import { PhotoService } from '../../../core/photos/photo.service';
import {
  clearRequestStatus,
  setError,
  trackRequest,
  withRequestStatus,
} from '../../../shared/state/request-status.feature';

/** The same prefixes the API uses for its own PDF file names. */
function documentFilePrefix(kind: DocumentVersionDto['kind']): string {
  return kind === 'Estimate' ? 'estimate' : kind === 'Completion' ? 'completion-summary' : 'intake-receipt';
}

const DEFAULT_SETTINGS: WorkshopDocumentSettingsDto = {
  linkDefaultDays: 30,
  deleteAfterDeliveryDefault: true,
  deleteAfterDeliveryDays: 7,
};

interface JobDocumentsState {
  readonly jobId: string;
  readonly loading: boolean;
  readonly versions: readonly DocumentVersionDto[];
  readonly defaultLanguage: string;
  readonly linkDefaults: WorkshopDocumentSettingsDto;
  readonly photos: readonly JobPhotoDto[];
  readonly selectedPhotoIds: readonly string[];
  readonly selectedLanguage: string;
  readonly preview: DocumentPreviewDto | null;
  readonly pendingRequestKey: string | null;
  readonly shareTarget: DocumentVersionDto | null;
  readonly createdLink: CreatedDocumentLinkDto | null;
}

const initialState: JobDocumentsState = {
  jobId: '',
  loading: false,
  versions: [],
  defaultLanguage: 'en-IN',
  linkDefaults: DEFAULT_SETTINGS,
  photos: [],
  selectedPhotoIds: [],
  selectedLanguage: 'en-IN',
  preview: null,
  pendingRequestKey: null,
  shareTarget: null,
  createdLink: null,
};

/** State for the Documents tab of one job. Provided by {@link JobDocumentsComponent}. */
export const JobDocumentsStore = signalStore(
  withState(initialState),
  withRequestStatus(),
  withProps(() => ({
    _docs: inject(DocumentService),
    _photos: inject(PhotoService),
    _transloco: inject(TranslocoService),
    _toast: inject(IbToastService),
  })),
  withMethods((store) => ({
    _problem: (err: unknown): string => extractProblemMessage(err, store._transloco),
    togglePhoto(photoId: string): void {
      const current = store.selectedPhotoIds();
      const next = current.includes(photoId) ? current.filter((id) => id !== photoId) : [...current, photoId];
      patchState(store, { selectedPhotoIds: next, preview: null, pendingRequestKey: null });
    },
    setLanguage(language: string): void {
      patchState(store, { selectedLanguage: language, preview: null, pendingRequestKey: null });
    },
    clearPreview(): void {
      patchState(store, { preview: null, pendingRequestKey: null });
    },
    openSharePanel(version: DocumentVersionDto): void {
      patchState(store, { shareTarget: version, createdLink: null }, clearRequestStatus());
    },
    closeSharePanel(): void {
      patchState(store, { shareTarget: null, createdLink: null }, clearRequestStatus());
    },
  })),
  withMethods((store) => {
    const load = rxMethod<string>(
      pipe(
        tap((jobId) => {
          const isNewJob = jobId !== store.jobId();
          patchState(
            store,
            isNewJob
              ? {
                  ...initialState,
                  jobId,
                  loading: true,
                }
              : { jobId, loading: true },
            clearRequestStatus(),
          );
        }),
        switchMap((jobId) => {
          if (!jobId) {
            patchState(store, initialState);
            return EMPTY;
          }
          return forkJoin({
            docs: store._docs.listForJob(jobId),
            photos: store._photos.list(jobId).pipe(catchError(() => of([] as readonly JobPhotoDto[]))),
          }).pipe(
            tapResponse({
              next: ({ docs, photos }) => {
                const selectedPhotoIds =
                  store.selectedPhotoIds().length > 0
                    ? store.selectedPhotoIds().filter((id) => photos.some((p) => p.id === id))
                    : photos.map((p) => p.id);
                const selectedLanguage = store.versions().length === 0 ? docs.defaultLanguage : store.selectedLanguage();
                patchState(store, {
                  loading: false,
                  versions: docs.versions,
                  defaultLanguage: docs.defaultLanguage,
                  linkDefaults: docs.linkDefaults,
                  photos,
                  selectedPhotoIds,
                  selectedLanguage,
                });
              },
              error: (err: unknown) => patchState(store, { loading: false }, setError(store._problem(err))),
            }),
          );
        }),
      ),
    );
    return {
      load,
      reload(): void {
        if (store.jobId()) {
          load(store.jobId());
        }
      },
    };
  }),
  withMethods((store) => ({
    async requestPreview(expectedRevision: number): Promise<void> {
      if (!store.jobId() || store.busy()) {
        return;
      }
      await trackRequest(store, store._problem, async () => {
        const preview = await firstValueFrom(
          store._docs.preview(store.jobId(), {
            kind: 'Intake',
            expectedRevision,
            language: store.selectedLanguage(),
            photoIds: store.selectedPhotoIds(),
          }),
        );
        patchState(store, { preview, pendingRequestKey: crypto.randomUUID() });
      });
    },
    async createVersion(expectedRevision: number, onRevisionConflict: () => void): Promise<DocumentVersionDto | null> {
      if (!store.jobId() || store.busy()) {
        return null;
      }
      const requestKey = store.pendingRequestKey() ?? crypto.randomUUID();
      patchState(store, { pendingRequestKey: requestKey });
      return trackRequest(store, store._problem, async () => {
        try {
          const version = await firstValueFrom(
            store._docs.createVersion(store.jobId(), {
              kind: 'Intake',
              expectedRevision,
              requestKey,
              language: store.selectedLanguage(),
              photoIds: store.selectedPhotoIds(),
            }),
          );
          patchState(store, { preview: null, pendingRequestKey: null });
          store._toast.show('success', store._transloco.translate('documents.versionSaved', { version: version.version }));
          if (version.jobId === store.jobId()) {
            patchState(store, { versions: [version, ...store.versions().filter((v) => v.id !== version.id)] });
            store.reload();
          }
          return version;
        } catch (err: unknown) {
          if (err instanceof HttpErrorResponse && err.status === 409) {
            patchState(store, { preview: null, pendingRequestKey: null });
            onRevisionConflict();
          }
          throw err;
        }
      });
    },
    async downloadPdf(version: DocumentVersionDto): Promise<void> {
      if (store.busy()) {
        return;
      }
      await trackRequest(store, store._problem, async () => {
        const blob = await firstValueFrom(store._docs.downloadPdf(version.id));
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = `${documentFilePrefix(version.kind)}-v${version.version}.pdf`;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 5_000);
      });
    },
  })),
  withMethods((store) => ({
    async createLink(
      documentId: string,
      body: CreateDocumentLinkRequest,
      onCustomerEmailUpdated: () => void,
    ): Promise<CreatedDocumentLinkDto | null> {
      if (store.busy()) {
        return null;
      }
      return trackRequest(store, store._problem, async () => {
        const jobId = store.jobId();
        const target = store.shareTarget();
        const created = await firstValueFrom(store._docs.createLink(documentId, body)).catch((err: unknown) => {
          // Sent without asking staff, and WhatsApp cannot reach the customer: the open panel asks for an email.
          if (body.recipientEmail === null && extractProblemCode(err) === 'DocumentLink.EmailRequired') return null;
          throw err;
        });
        if (!created) return null;
        if (jobId !== store.jobId() || target !== store.shareTarget()) return null;
        patchState(store, { createdLink: created });
        onCustomerEmailUpdated();
        store.reload();
        return created;
      });
    },
    async recordLinkShared(event: { readonly linkId: string; readonly channel: DocumentShareChannel }): Promise<void> {
      try {
        await firstValueFrom(store._docs.recordLinkShared(event.linkId, event.channel));
      } catch {
        // Best-effort history logging after phone share sheet or copy completes.
      }
    },
    async resendCode(linkId: string): Promise<void> {
      if (store.busy()) {
        return;
      }
      await trackRequest(store, store._problem, async () => {
        const result = await firstValueFrom(store._docs.resendCode(linkId));
        store._toast.show(
          'success',
          store._transloco.translate('documents.codeResent', { email: result.recipientEmailMasked }),
        );
        store.reload();
      });
    },
    async revokeLink(linkId: string): Promise<void> {
      if (store.busy()) {
        return;
      }
      await trackRequest(store, store._problem, async () => {
        await firstValueFrom(store._docs.revokeLink(linkId));
        store._toast.show('success', store._transloco.translate('documents.linkRevoked'));
        store.reload();
      });
    },
  })),
);
