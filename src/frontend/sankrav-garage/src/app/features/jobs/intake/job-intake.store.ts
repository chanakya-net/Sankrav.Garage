import { HttpErrorResponse } from '@angular/common/http';
import { computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { EMPTY, exhaustMap, pipe, switchMap, tap } from 'rxjs';
import type { CustomerDto, VehicleDto } from '../../../core/api/jobs.contracts';
import { extractProblemCode, extractProblemMessage } from '../../../core/api/problem-error';
import { AuthService } from '../../../core/auth/auth.service';
import {
  EMPTY_INTAKE_FORM,
  type IntakeDraft,
  type IntakeFormValue,
  isDraftEmpty,
  loadIntakeDraft,
  removeIntakeDraft,
  saveIntakeDraft,
} from '../../../core/jobs/intake-draft.storage';
import { intakeFromForm } from '../../../core/jobs/job-presentation';
import { JobService, isRetryableFailure, newClientId } from '../../../core/jobs/job.service';
import { parseRupees } from '../../../core/money/money';
import { ownerKey } from '../../../core/outbox/outbox.model';
import { OutboxService } from '../../../core/outbox/outbox.service';
import type { PickedCustomerVehicle } from './customer-picker.component';

interface JobIntakeState {
  readonly step: 'details' | 'photos' | 'estimate';
  readonly estimate: string;
  readonly customer: CustomerDto | null;
  readonly vehicle: VehicleDto | null;
  readonly form: IntakeFormValue;
  /** Made once per draft and reused on every retry: a lost reply never opens two jobs. */
  readonly requestKey: string | null;
  readonly draftRestored: boolean;
  readonly submitting: boolean;
  readonly lostReply: boolean;
  /** The server already used this request key for a different job: offer a clean start. */
  readonly keyReused: boolean;
  readonly errorMessage: string | null;
}

const initialState: JobIntakeState = {
  step: 'details',
  estimate: '',
  customer: null,
  vehicle: null,
  form: EMPTY_INTAKE_FORM,
  requestKey: null,
  draftRestored: false,
  submitting: false,
  lostReply: false,
  keyReused: false,
  errorMessage: null,
};

/**
 * One intake on this phone. The half-filled draft is kept per person and workshop so a dropped
 * connection or a closed tab loses nothing; it is removed once the job opens.
 */
export const JobIntakeStore = signalStore(
  withState(initialState),
  withProps(() => {
    const auth = inject(AuthService);
    return {
      _jobs: inject(JobService),
      _outbox: inject(OutboxService),
      _auth: auth,
      _router: inject(Router),
      _transloco: inject(TranslocoService),
      _toast: inject(IbToastService),
      _userId: auth.user()?.id ?? '',
      _workshopId: auth.activeWorkshopId() ?? '',
    };
  }),
  withComputed(({ customer, vehicle, estimate, requestKey, _outbox, _auth }) => ({
    timeZone: computed(() => _auth.activeWorkshop()?.timeZone ?? 'UTC'),
    target: computed(() => 'intake:' + requestKey()),
    preparing: computed(() => _outbox.preparingFor('intake:' + requestKey()).length > 0),
    amount: computed(() => {
      const value = estimate().trim();
      if (value.includes(',') && !/^(?:\d{1,2}(?:,\d{2})*|\d{1,3}(?:,\d{3})*),\d{3}(?:\.\d{1,2})?$/.test(value)) return null;
      return /^100000000(?:\.0{1,2})?$/.test(value.replaceAll(',', '')) ? 10000000000n : parseRupees(value);
    }),
    hasVehicle: computed(() => customer() !== null && vehicle() !== null),
  })),
  withProps((store) => {
    const owner = ownerKey(store._userId, store._workshopId);
    const current = () => store._auth.user()?.id === store._userId && store._auth.activeWorkshopId() === store._workshopId;
    const persist = (): void => {
      if (current()) saveDraft(store._userId, store._workshopId, store);
    };
    return { _owner: owner, _current: current, _persist: persist };
  }),
  withMethods((store) => {
    const locked = () => store.submitting() || store.lostReply() || store.keyReused() || store.preparing();
    const discard = () => {
      if (store.requestKey()) {
        void store._outbox.finishDraft(store._owner, store.target()).catch(() => {
          if (store._current()) patchState(store, { errorMessage: store._transloco.translate('errors.generic') });
        });
      }
    };

    return {
      next(): void {
        if (!store.hasVehicle() || locked() || store.step() === 'estimate') return;
        patchState(store, {
          step: store.step() === 'details' ? 'photos' : 'estimate',
          requestKey: store.requestKey() ?? newClientId(),
          draftRestored: false,
        });
        store._persist();
      },
      back(): void {
        if (locked()) return;
        patchState(store, { step: store.step() === 'estimate' ? 'photos' : 'details', errorMessage: null });
        store._persist();
      },
      setEstimate(estimate: string): void {
        if (locked() || store.step() !== 'estimate') return;
        patchState(store, { estimate });
        store._persist();
      },
      /** Follows the intake form; every change is saved to the draft. */
      formChanged: rxMethod<IntakeFormValue>(
        tap((form) => {
          if (locked() || store.step() !== 'details') return;
          patchState(store, { form });
          store._persist();
        }),
      ),
      pick({ customer, vehicle }: PickedCustomerVehicle): void {
        if (locked()) return;
        patchState(store, { customer, vehicle });
        store._persist();
      },
      /** Another customer or vehicle is another job, so it gets its own request key. */
      changeCustomer(): void {
        if (locked()) return;
        discard();
        patchState(store, {
          estimate: '',
          customer: null,
          vehicle: null,
          requestKey: null,
          keyReused: false,
          lostReply: false,
          errorMessage: null,
        });
        store._persist();
      },
      startOver(): boolean {
        if (store.submitting() || store.preparing()) return false;
        discard();
        removeIntakeDraft(store._userId, store._workshopId);
        patchState(store, { ...initialState });
        return true;
      },
    };
  }),
  withMethods((store) => {
    return {
      /** exhaustMap: a second tap on Open while the first is on its way is ignored. */
      openJob: rxMethod<void>(
        pipe(
          exhaustMap(() => {
            const customer = store.customer();
            const vehicle = store.vehicle();
            const amount = store.amount();
            if (
              !store._current() || !customer || !vehicle || amount === null || store.step() !== 'estimate' ||
              store.preparing() || store.keyReused() || store.submitting()
            ) {
              return EMPTY;
            }
            const requestKey = store.requestKey() ?? newClientId();
            patchState(store, { requestKey, submitting: true, errorMessage: null });
            store._persist();
            const { intake, expectedHandover } = intakeFromForm(store.form());
            return store._jobs
              .open({
                requestKey,
                customerId: customer.id,
                vehicleId: vehicle.id,
                intake: { ...intake, roughEstimatePaise: Number(amount) },
                expectedHandover,
              })
              .pipe(
                switchMap((job) => store._outbox.finishDraft(store._owner, store.target(), job.id).then(() => job)),
                tapResponse({
                  next: (job) => {
                    if (!store._current()) return;
                    removeIntakeDraft(store._userId, store._workshopId);
                    patchState(store, { submitting: false });
                    store._toast.show('success', store._transloco.translate('intake.opened', { number: job.jobNumber }));
                    void store._router.navigate(['/app/jobs', job.id], { replaceUrl: true, queryParams: { share: 'intake' } });
                  },
                  error: (err: unknown) => {
                    if (!store._current()) return;
                    patchState(store, failureState(err, store._transloco));
                    store._persist();
                  },
                }),
              );
          }),
        ),
      ),
    };
  }),
  withHooks({
    onInit(store) {
      const restored =
        store._userId && store._workshopId ? loadIntakeDraft(store._userId, store._workshopId) : null;
      if (restored) {
        patchState(store, {
          customer: restored.customer,
          vehicle: restored.vehicle,
          form: restored.form,
          requestKey: restored.requestKey,
          step: restored.requestKey ? restored.step ?? 'details' : 'details',
          estimate: restored.estimate ?? '',
          lostReply: restored.pending === true,
          errorMessage: restored.pending ? store._transloco.translate('intake.lostReply') : null,
          draftRestored: !isDraftEmpty(restored),
        });
      }
    },
  }),
);

interface DraftSource {
  readonly estimate: () => string;
  readonly step: () => JobIntakeState['step'];
  readonly submitting: () => boolean;
  readonly lostReply: () => boolean;
  readonly customer: () => CustomerDto | null;
  readonly vehicle: () => VehicleDto | null;
  readonly form: () => IntakeFormValue;
  readonly requestKey: () => string | null;
}

function saveDraft(userId: string, workshopId: string, source: DraftSource): void {
  if (!userId || !workshopId) {
    return;
  }
  const draft: IntakeDraft = {
    customer: source.customer(),
    vehicle: source.vehicle(),
    form: source.form(),
    estimate: source.estimate(),
    step: source.step(),
    pending: source.submitting() || source.lostReply(),
    requestKey: source.requestKey(),
    savedAt: new Date().toISOString(),
  };
  if (isDraftEmpty(draft) && !draft.requestKey) {
    removeIntakeDraft(userId, workshopId);
    return;
  }
  saveIntakeDraft(userId, workshopId, draft);
}

function failureState(err: unknown, transloco: TranslocoService): Partial<JobIntakeState> {
  // A storage error while attaching the photos can follow a successful job POST.
  const retryable = !(err instanceof HttpErrorResponse) || isRetryableFailure(err) || err.status === 408 || err.status === 425;
  const keyReused = extractProblemCode(err) === 'Job.RequestKeyReused';
  // The key-reused notice carries its own message and "Start over"; the general banner stays empty.
  const errorMessage = keyReused
    ? null
    : retryable
      ? transloco.translate('intake.lostReply')
      : extractProblemMessage(err, transloco);
  return { submitting: false, lostReply: retryable, keyReused, errorMessage };
}
