import { computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { EMPTY, exhaustMap, pipe, tap } from 'rxjs';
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
import type { PickedCustomerVehicle } from './customer-picker.component';

interface JobIntakeState {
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
      _router: inject(Router),
      _transloco: inject(TranslocoService),
      _toast: inject(IbToastService),
      _userId: auth.user()?.id ?? '',
      _workshopId: auth.activeWorkshopId() ?? '',
    };
  }),
  withComputed(({ customer, vehicle }) => ({
    hasVehicle: computed(() => customer() !== null && vehicle() !== null),
  })),
  withMethods((store) => {
    const persist = (): void => saveDraft(store._userId, store._workshopId, store);

    return {
      /** Follows the intake form; every change is saved to the draft. */
      formChanged: rxMethod<IntakeFormValue>(
        tap((form) => {
          patchState(store, { form });
          persist();
        }),
      ),
      pick({ customer, vehicle }: PickedCustomerVehicle): void {
        patchState(store, { customer, vehicle });
        persist();
      },
      /** Another customer or vehicle is another job, so it gets its own request key. */
      changeCustomer(): void {
        patchState(store, {
          customer: null,
          vehicle: null,
          requestKey: null,
          keyReused: false,
          lostReply: false,
          errorMessage: null,
        });
        persist();
      },
      startOver(): void {
        removeIntakeDraft(store._userId, store._workshopId);
        patchState(store, { ...initialState });
      },
      /** exhaustMap: a second tap on Open while the first is on its way is ignored. */
      openJob: rxMethod<void>(
        pipe(
          exhaustMap(() => {
            const customer = store.customer();
            const vehicle = store.vehicle();
            if (!customer || !vehicle) {
              return EMPTY;
            }
            const requestKey = store.requestKey() ?? newClientId();
            patchState(store, { requestKey, submitting: true, errorMessage: null });
            persist();
            const { intake, expectedHandover } = intakeFromForm(store.form());
            return store._jobs
              .open({ requestKey, customerId: customer.id, vehicleId: vehicle.id, intake, expectedHandover })
              .pipe(
                tapResponse({
                  next: (job) => {
                    removeIntakeDraft(store._userId, store._workshopId);
                    patchState(store, { submitting: false });
                    store._toast.show('success', store._transloco.translate('intake.opened', { number: job.jobNumber }));
                    void store._router.navigate(['/app/jobs', job.id], { replaceUrl: true, queryParams: { photos: 'intake' } });
                  },
                  error: (err: unknown) => patchState(store, failureState(err, store._transloco)),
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
          draftRestored: !isDraftEmpty(restored),
        });
      }
    },
  }),
);

interface DraftSource {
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
  const retryable = isRetryableFailure(err);
  const keyReused = extractProblemCode(err) === 'Job.RequestKeyReused';
  // The key-reused notice carries its own message and "Start over"; the general banner stays empty.
  const errorMessage = keyReused
    ? null
    : retryable
      ? transloco.translate('intake.lostReply')
      : extractProblemMessage(err, transloco);
  return { submitting: false, lostReply: retryable, keyReused, errorMessage };
}
