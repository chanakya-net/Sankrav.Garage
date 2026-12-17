import { DestroyRef, computed, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { type Observable, exhaustMap, filter, forkJoin, map, of, pipe, switchMap, tap } from 'rxjs';
import type { JobAssigneeDto, JobDetailDto, JobNoteDto } from '../../../core/api/jobs.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { AuthService } from '../../../core/auth/auth.service';
import {
  intakeFromForm,
  isClosedStatus,
  isDeskRole,
  isHandoverOverdue,
} from '../../../core/jobs/job-presentation';
import { JobService, extractRevisionConflict, newClientId } from '../../../core/jobs/job.service';
import { OutboxService } from '../../../core/outbox/outbox.service';
import {
  clearRequestStatus,
  setError,
  setFulfilled,
  setPending,
  withRequestStatus,
} from '../../../shared/state/request-status.feature';
import { type JobChange, type JobConflict, applyChangeLocally } from './job-change';

interface PendingNote {
  readonly noteId: string;
  readonly body: string;
}

interface JobDetailState {
  readonly jobId: string | null;
  readonly job: JobDetailDto | null;
  readonly assignees: readonly JobAssigneeDto[];
  readonly loading: boolean;
  readonly editing: boolean;
  readonly conflict: JobConflict | null;
  readonly noteSaving: boolean;
  readonly noteError: string | null;
  /** Made once per note and reused on retry; a changed body is a different note and gets a new id. */
  readonly pendingNote: PendingNote | null;
}

const initialState: JobDetailState = {
  jobId: null,
  job: null,
  assignees: [],
  loading: false,
  editing: false,
  conflict: null,
  noteSaving: false,
  noteError: null,
  pendingNote: null,
};

/** One job: its details, the edits made to it, and the side-by-side choice when someone else saved first. */
export const JobDetailStore = signalStore(
  withState(initialState),
  withRequestStatus(),
  withProps(() => ({
    _jobsApi: inject(JobService),
    _auth: inject(AuthService),
    _transloco: inject(TranslocoService),
    _toast: inject(IbToastService),
    _outbox: inject(OutboxService),
  })),
  withComputed(({ job, _auth }) => ({
    isDesk: computed(() => isDeskRole(_auth.activeWorkshop()?.role)),
    isClosed: computed(() => {
      const current = job();
      return current ? isClosedStatus(current.workStatus) : false;
    }),
    overdue: computed(() => {
      const current = job();
      return current ? isHandoverOverdue(current.expectedHandover, current.workStatus, current.timeZone) : false;
    }),
    /** Changes whenever the job changes, so the history reloads. */
    historyVersion: computed(() => {
      const current = job();
      return current ? `${current.revision}:${current.notes.length}` : '';
    }),
  })),
  withComputed(({ isDesk, isClosed }) => ({
    canEditIntake: computed(() => isDesk() && !isClosed()),
  })),
  withMethods((store) => {
    /** switchMap: moving to another job drops the reply for the previous one. */
    const load = rxMethod<string>(
      pipe(
        // Another job starts from nothing; reloading the same job keeps it, and any unsaved edit, on screen.
        tap((jobId) =>
          patchState(
            store,
            jobId === store.jobId() ? { loading: true } : { ...initialState, jobId, loading: true },
            clearRequestStatus(),
          ),
        ),
        switchMap((jobId) =>
          forkJoin({
            job: store._jobsApi.get(jobId),
            assignees: store.isDesk() ? store._jobsApi.listAssignees() : of<readonly JobAssigneeDto[]>([]),
          }).pipe(
            tapResponse({
              next: ({ job, assignees }) => patchState(store, { job, assignees, loading: false }),
              error: (err: unknown) =>
                patchState(store, { loading: false }, setError(extractProblemMessage(err, store._transloco))),
            }),
          ),
        ),
      ),
    );
    return {
      load,
      reload(): void {
        const jobId = store.jobId();
        if (jobId) {
          load(jobId);
        }
      },
      startEditing(): void {
        patchState(store, { editing: true });
      },
      stopEditing(): void {
        patchState(store, { editing: false });
      },
    };
  }),
  withMethods((store) => {
    /** exhaustMap: a second tap while a change is on its way is ignored. A 409 opens the side-by-side choice. */
    const submit = rxMethod<JobChange>(
      pipe(
        map((change) => ({ change, base: store.job() })),
        filter((attempt): attempt is { change: JobChange; base: JobDetailDto } => attempt.base !== null),
        exhaustMap(({ change, base }) => {
          patchState(store, setPending());
          return sendChange(store._jobsApi, base, change).pipe(
            tapResponse({
              next: (job) => {
                patchState(store, { job, editing: change.kind === 'intake' ? false : store.editing() }, setFulfilled());
                store._toast.show('success', store._transloco.translate('jobs.detail.saved'));
              },
              error: (err: unknown) => {
                const theirs = extractRevisionConflict(err);
                if (theirs) {
                  const mine = applyChangeLocally(base, change, store.assignees());
                  patchState(store, { conflict: { change, mine, theirs } }, clearRequestStatus());
                } else {
                  patchState(store, setError(extractProblemMessage(err, store._transloco)));
                }
              },
            }),
          );
        }),
      ),
    );
    return {
      submit,
      /** Adopt the server's version and drop the unsaved edit. */
      keepTheirs(): void {
        const conflict = store.conflict();
        if (conflict) {
          patchState(store, { job: conflict.theirs, conflict: null, editing: false });
        }
      },
      /** Resend the same edit against the revision the person has now seen. */
      applyMine(): void {
        const conflict = store.conflict();
        if (!conflict) {
          return;
        }
        patchState(store, { job: conflict.theirs, conflict: null });
        // A job closed in the meantime cannot take the edit; show it as it is now.
        if (isClosedStatus(conflict.theirs.workStatus)) {
          patchState(store, { editing: false });
          return;
        }
        submit(conflict.change);
      },
    };
  }),
  withMethods((store) => ({
    /**
     * Notes carry no revision: two phones can add notes to one job at once. The note is saved on the phone
     * first and sent by the outbox (plan 3.5), so a lost reply or no network never loses it. Resolves true
     * once it is safely on the phone, so the screen can clear the box. The id is made once per note body.
     */
    async addNote(text: string): Promise<boolean> {
      const job = store.job();
      const body = text.trim();
      if (!job || !body || store.noteSaving()) {
        return false;
      }
      const previous = store.pendingNote();
      const pending = previous?.body === body ? previous : { noteId: newClientId(), body };
      patchState(store, { pendingNote: pending, noteSaving: true, noteError: null });
      const queued = await store._outbox.addNote(job.id, pending.noteId, body).catch(() => false);
      patchState(store, {
        noteSaving: false,
        pendingNote: queued ? null : pending,
        noteError: queued ? null : store._transloco.translate('jobs.detail.noteRetry'),
      });
      return queued;
    },
  })),
  withHooks({
    onInit(store) {
      // A note sent by the outbox joins the job on screen, but only if it belongs to the job shown now.
      store._outbox.sent$.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(({ item, body }) => {
        const note = body as JobNoteDto | null;
        if (item.kind === 'note' && item.jobId === store.job()?.id && note?.id) {
          patchState(store, (state) => ({ job: state.job ? withNote(state.job, note) : state.job }));
        }
      });
    },
  }),
);

/** Sends a change with the revision the person was looking at. */
function sendChange(api: JobService, base: JobDetailDto, change: JobChange): Observable<JobDetailDto> {
  const jobId = base.id;
  const expectedRevision = base.revision;
  switch (change.kind) {
    case 'intake': {
      const { intake, expectedHandover } = intakeFromForm(change.form);
      return api.updateIntake(jobId, { expectedRevision, intake, expectedHandover });
    }
    case 'status':
      return api.changeStatus(jobId, {
        expectedRevision,
        status: change.status,
        ...(change.delayReason ? { delayReason: change.delayReason } : {}),
      });
    case 'delay':
      // The status is the one on screen now: after a conflict that is the other person's newer status.
      return api.changeStatus(jobId, { expectedRevision, status: base.workStatus, delayReason: change.delayReason });
    case 'assignment':
      return api.changeAssignment(jobId, { expectedRevision, memberId: change.memberId });
  }
}

function withNote(job: JobDetailDto, note: JobNoteDto): JobDetailDto {
  return { ...job, notes: [...job.notes.filter((n) => n.id !== note.id), note] };
}
