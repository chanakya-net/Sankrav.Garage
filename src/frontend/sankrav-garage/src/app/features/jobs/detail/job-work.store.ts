import { HttpErrorResponse } from '@angular/common/http';
import { computed, effect, inject, untracked } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { IbToastService } from '@sankrav.garage/ui';
import { type Observable, Subject, firstValueFrom, takeUntil } from 'rxjs';
import type {
  FavouriteDto,
  JobLineDto,
  JobLineRequest,
  JobWorkDto,
  RecordApprovalRequest,
  WorkEntryRequest,
} from '../../../core/api/work.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { AuthService } from '../../../core/auth/auth.service';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopShort } from '../../../core/jobs/job-presentation';
import { WorkService } from '../../../core/work/work.service';
import { JobDetailStore } from './job-detail.store';
import { clearRequestStatus, setError, trackRequest, withRequestStatus } from '../../../shared/state/request-status.feature';

/** firstValueFrom rejects with EmptyError when a newer load cut this one short. */
function isCancelled(err: unknown): boolean {
  return err instanceof Error && err.name === 'EmptyError';
}

/** A line as typed in the form, before the revision is added. */
export type LineDraft = Omit<JobLineRequest, 'expectedRevision'>;

interface JobWorkState {
  readonly jobId: string;
  readonly loading: boolean;
  readonly work: JobWorkDto | null;
  readonly favourites: readonly FavouriteDto[];
  /**
   * Kept between retries so a repeated tap never makes a second estimate or summary. Each key belongs to the inputs it
   * was first sent with; when those change (a newer revision, another language, a different reason or bill number) a
   * new key is made, because the server refuses a reused key with a different body (409 Job.RequestKeyReused).
   */
  readonly estimateKey: string | null;
  readonly estimateKeyInputs: string | null;
  readonly completionKey: string | null;
  readonly completionKeyInputs: string | null;
  /** Lines the server named when it refused a completion (Completion.LinesNeedApproval); highlighted until the next answer. */
  readonly blockedLineIds: readonly string[];
}

const initialState: JobWorkState = {
  jobId: '',
  loading: false,
  work: null,
  favourites: [],
  estimateKey: null,
  estimateKeyInputs: null,
  completionKey: null,
  completionKeyInputs: null,
  blockedLineIds: [],
};

/** The lineIds a Completion.LinesNeedApproval problem carries, or none. */
export function blockedLines(err: unknown): readonly string[] {
  if (!(err instanceof HttpErrorResponse)) {
    return [];
  }
  const body = err.error as { code?: unknown; lineIds?: unknown } | null;
  if (body?.code !== 'Completion.LinesNeedApproval' || !Array.isArray(body.lineIds)) {
    return [];
  }
  return body.lineIds.filter((id): id is string => typeof id === 'string');
}

/** The lines still waiting for the customer's answer. */
function waiting(lines: readonly JobLineDto[]): readonly JobLineDto[] {
  return lines.filter((l) => l.status === 'NeedsApproval');
}

/**
 * The lines the latest unanswered estimate asked about, by the line IDs frozen with it. Null when it is answered or
 * when one of those lines has since been removed from the job.
 */
export function estimateApprovalLines(work: JobWorkDto | null): readonly JobLineDto[] | null {
  const latest = work?.estimates[0];
  if (!work || !latest || latest.decision !== null || latest.approvalLineIds.length === 0) {
    return null;
  }
  const byId = new Map(work.lines.map((l) => [l.id, l]));
  const asked = latest.approvalLineIds
    .map((id) => byId.get(id))
    .filter((l): l is JobLineDto => l !== undefined);
  return asked.length === latest.approvalLineIds.length ? asked : null;
}

/**
 * The asked lines while the estimate still matches the job: the lines waiting for approval are exactly the ones it
 * asked about (none added, none dropped to not priced or covered) and none has changed since it was made. Null means
 * the lines moved on and a new estimate is needed.
 */
export function estimateAskedLines(work: JobWorkDto | null): readonly JobLineDto[] | null {
  const asked = estimateApprovalLines(work);
  const latest = work?.estimates[0];
  if (!work || !latest || !asked) {
    return null;
  }
  const made = Date.parse(latest.createdAt);
  const waitingIds = new Set(waiting(work.lines).map((l) => l.id));
  const same =
    waitingIds.size === asked.length &&
    asked.every((l) => waitingIds.has(l.id) && Date.parse(l.updatedAt) <= made);
  return same ? asked : null;
}

/** The latest estimate is still waiting for an answer about some lines. */
function latestUnanswered(work: JobWorkDto): boolean {
  const latest = work.estimates[0];
  return !!latest && latest.decision === null && latest.approvalLineIds.length > 0;
}

/**
 * State for the Work tab of one job: lines, what was used, estimates, approvals, completion and delivery.
 * Every write returns the whole tab, so the screen always shows what the server decided.
 */
export const JobWorkStore = signalStore(
  withState(initialState),
  withRequestStatus(),
  withProps(() => ({
    _api: inject(WorkService),
    _detail: inject(JobDetailStore, { optional: true }),
    _transloco: inject(TranslocoService),
    _toast: inject(IbToastService),
    _localization: inject(LocalizationService),
    _auth: inject(AuthService),
    /** Emits to drop a load still on its way, as switchMap would. */
    _cancelLoad: new Subject<void>(),
    /**
     * Bumped whenever the tab starts showing another job or is emptied for another workshop. A write remembers the
     * value it started with, so its late answer is dropped even when the same job ID is opened again afterwards.
     * `load` counts loads, so a load cut short by a newer one (even for the same job) never changes what is shown.
     */
    _view: { epoch: 0, load: 0 },
  })),
  withComputed(({ work, _detail }) => ({
    workComplete: computed(() => {
      const current = work();
      return current?.workStatus === 'WorkComplete' ||
        (current !== null && _detail?.job()?.id === current.jobId && !!_detail?.workComplete());
    }),
    canDeliver: computed(() => {
      const current = work();
      return current?.workStatus === 'WorkComplete' && current.permissions.canCompleteAndDeliver &&
        current.handover.latestCompletionVersion !== null && !!current.handover.completedAt && !current.handover.deliveredAt &&
        (!_detail?.job() || _detail.job()?.revision === current.revision);
    }),
    permissions: computed(() => work()?.permissions ?? null),
    lines: computed(() => work()?.lines ?? []),
    latestEstimate: computed(() => work()?.estimates[0] ?? null),
    needsAttention: computed(() => (work()?.lines ?? []).filter((l) => l.attention !== 'None')),
    /**
     * The lines waiting for approval are not the ones the latest estimate shows as they are now: there is no estimate
     * yet, it was answered already, or a line was added, changed, removed or stopped waiting since it was made. An
     * unanswered estimate whose lines all stopped waiting is out of date too, so a new one replaces what the customer
     * would otherwise still be asked.
     */
    estimateOutOfDate: computed(() => {
      const current = work();
      if (!current || (waiting(current.lines).length === 0 && !latestUnanswered(current))) {
        return false;
      }
      return estimateAskedLines(current) === null;
    }),
  })),
  withMethods((store) => {
    const problem = (err: unknown): string => extractProblemMessage(err, store._transloco);
    const toast = (key: string): void => {
      store._toast.show('success', store._transloco.translate(key));
    };
    /** True while the tab still shows what it showed when this was called. */
    const stillShowing = (): (() => boolean) => {
      const jobId = store.jobId();
      const epoch = store._view.epoch;
      return () => store.jobId() === jobId && store._view.epoch === epoch;
    };
    const reloadQuietly = async (jobId: string, current: () => boolean): Promise<void> => {
      try {
        const work = await firstValueFrom(store._api.get(jobId).pipe(takeUntil(store._cancelLoad)));
        if (current()) {
          patchState(store, { work });
        }
      } catch {
        // The error banner already explains the failed write.
      }
    };
    return {
      _reloadQuietly: reloadQuietly,
      _stillShowing: stillShowing,
      _problem: problem,
      _notify: toast,
      _revision: (): number => store.work()?.revision ?? 0,
      _language: (): string => store._localization.currentLanguage(),
      /** A server time in the workshop's time zone and the chosen language. */
      time: (value: string | null | undefined): string =>
        formatWorkshopShort(value, store._localization.currentLanguage(), store.work()?.timeZone ?? 'Asia/Kolkata'),
      /**
       * Runs a write; when it fails the tab reloads, so the next tap uses fresh data and revision. A second tap while
       * a write is on its way is ignored, and an answer for a job (or workshop) the tab no longer shows is dropped
       * before it touches anything, the busy flag and error banner included.
       */
      async _write(call: () => Observable<JobWorkDto>, successKey?: string, delivery = false): Promise<boolean> {
        if (store.busy() || (delivery ? !store.canDeliver() : store.workComplete())) {
          return false;
        }
        const jobId = store.jobId();
        const current = stillShowing();
        const result = await trackRequest(store, problem, () => firstValueFrom(call()), current);
        if (!current()) {
          return false;
        }
        if (result) {
          patchState(store, { work: result, blockedLineIds: [] });
          if (successKey) {
            toast(successKey);
          }
          return true;
        }
        if (store.errorMessage() && store.work()) {
          await reloadQuietly(jobId, current);
        }
        return false;
      },
    };
  }),
  withMethods((store) => ({
    /** Makes an estimate or summary with a request key kept across retries of the same inputs. */
    async _document(
      kind: 'estimate' | 'completion',
      inputs: string,
      call: (key: string) => Observable<{ readonly work: JobWorkDto }>,
      successKey: string,
    ): Promise<boolean> {
      if (store.busy() || store.workComplete()) {
        return false;
      }
      const jobId = store.jobId();
      const current = store._stillShowing();
      const remember = (key: string | null, keyInputs: string | null): void =>
        patchState(
          store,
          kind === 'estimate'
            ? { estimateKey: key, estimateKeyInputs: keyInputs }
            : { completionKey: key, completionKeyInputs: keyInputs },
        );
      const [kept, keptInputs] =
        kind === 'estimate'
          ? [store.estimateKey(), store.estimateKeyInputs()]
          : [store.completionKey(), store.completionKeyInputs()];
      const key = kept !== null && keptInputs === inputs ? kept : crypto.randomUUID();
      remember(key, inputs);
      patchState(store, { blockedLineIds: [] });
      const result = await trackRequest(
        store,
        store._problem,
        () =>
          firstValueFrom(call(key)).catch((err: unknown) => {
            if (current()) {
              patchState(store, { blockedLineIds: blockedLines(err) });
            }
            throw err;
          }),
        current,
      );
      if (!current()) {
        return false;
      }
      if (!result) {
        if (store.work()) {
          await store._reloadQuietly(jobId, current);
        }
        return false;
      }
      patchState(store, { work: result.work });
      remember(null, null);
      store._notify(successKey);
      return true;
    },
  })),
  withMethods((store) => {
    const problem = store._problem;
    const write = store._write;
    const revision = store._revision;
    const language = store._language;

    return {
      /** Loads one job's tab. A newer load drops the one before it, so a slow answer for another job never lands. */
      async load(jobId: string): Promise<void> {
        store._cancelLoad.next();
        if (jobId !== store.jobId()) {
          store._view.epoch++;
        }
        patchState(store, { ...(jobId === store.jobId() ? {} : initialState), jobId, loading: true }, clearRequestStatus());
        const token = ++store._view.load;
        const cancelled = (): boolean => store.jobId() !== jobId || store._view.load !== token;
        try {
          const work = await firstValueFrom(store._api.get(jobId).pipe(takeUntil(store._cancelLoad)));
          patchState(store, { work, loading: false });
          const favourites = await firstValueFrom(store._api.listFavourites().pipe(takeUntil(store._cancelLoad))).catch(
            () => [] as readonly FavouriteDto[],
          );
          if (!cancelled()) {
            patchState(store, { favourites });
          }
        } catch (err: unknown) {
          if (!cancelled() && !isCancelled(err)) {
            patchState(store, { loading: false }, setError(problem(err)));
          }
        }
      },
      /** Forgets everything shown, for example when the active workshop changes. */
      reset(): void {
        store._cancelLoad.next();
        store._view.epoch++;
        store._view.load++;
        patchState(store, initialState, clearRequestStatus());
      },
      reload(): Promise<void> {
        return this.load(store.jobId());
      },
      addLine(draft: LineDraft): Promise<boolean> {
        return write(() => store._api.addLine(store.jobId(), { ...draft, expectedRevision: revision() }), 'work.lineAdded');
      },
      updateLine(line: JobLineDto, draft: LineDraft): Promise<boolean> {
        return write(() => store._api.updateLine(store.jobId(), line.id, { ...draft, expectedRevision: revision() }), 'work.lineSaved');
      },
      removeLine(line: JobLineDto): Promise<boolean> {
        return write(() => store._api.removeLine(store.jobId(), line.id, revision()), 'work.lineRemoved');
      },
      recordUsed(line: JobLineDto, entry: Omit<WorkEntryRequest, 'entryId'>, entryId: string): Promise<boolean> {
        return write(() => store._api.recordEntry(store.jobId(), line.id, { ...entry, entryId }), 'work.usedRecorded');
      },
      createEstimate(): Promise<boolean> {
        const jobId = store.jobId();
        const expectedRevision = revision();
        const lang = language();
        return store._document(
          'estimate',
          JSON.stringify([jobId, expectedRevision, lang]),
          (key) => store._api.createEstimate(jobId, expectedRevision, key, lang),
          'work.estimateCreated',
        );
      },
    };
  }),
  withMethods((store) => {
    const write = store._write;
    const revision = store._revision;
    const language = store._language;

    return {
      sendForApproval(documentId: string): Promise<boolean> {
        return write(() => store._api.sendForApproval(documentId), 'work.approvalSent');
      },
      resendRequest(requestId: string): Promise<boolean> {
        return write(() => store._api.resendRequest(requestId), 'work.approvalResent');
      },
      cancelRequest(requestId: string): Promise<boolean> {
        return write(() => store._api.cancelRequest(requestId), 'work.approvalCancelled');
      },
      recordApproval(documentId: string, body: RecordApprovalRequest): Promise<boolean> {
        return write(() => store._api.recordApproval(documentId, body), 'work.approvalRecorded');
      },
      complete(differenceReason: string | null, externalBillNumber: string | null): Promise<boolean> {
        const jobId = store.jobId();
        const expectedRevision = revision();
        const lang = language();
        return store._document(
          'completion',
          JSON.stringify([jobId, expectedRevision, lang, differenceReason, externalBillNumber]),
          (key) =>
            store._api.complete(jobId, { expectedRevision, requestKey: key, language: lang, differenceReason, externalBillNumber }),
          'work.completed',
        );
      },
      deliver(): Promise<boolean> {
        const frozenBill = store.work()?.handover.externalBillNumber ?? null;
        return write(() => store._api.deliver(store.jobId(), revision(), frozenBill), 'work.delivered', true);
      },
    };
  }),
  withHooks({
    onInit(store) {
      // Signing in to another workshop: nothing from the old one may stay on screen or land late.
      let workshopId = untracked(() => store._auth.activeWorkshopId());
      effect(() => {
        const current = store._auth.activeWorkshopId();
        if (current !== workshopId) {
          workshopId = current;
          untracked(() => store.reset());
        }
      });
    },
    onDestroy(store) {
      store._cancelLoad.next();
      store._cancelLoad.complete();
    },
  }),
);
