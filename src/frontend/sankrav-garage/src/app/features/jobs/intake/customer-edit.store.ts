import { inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { EMPTY, firstValueFrom, pipe, switchMap, tap } from 'rxjs';
import type { CreateCustomerRequest, CustomerDto, VehicleDto } from '../../../core/api/jobs.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { CustomerService } from '../../../core/customers/customer.service';
import {
  clearRequestStatus,
  setError,
  trackRequest,
  withRequestStatus,
} from '../../../shared/state/request-status.feature';
import { pauseInTyping } from './customer-picker.store';

interface CustomerEditState {
  /** The vehicle being handed to a new owner, if any. */
  readonly moving: VehicleDto | null;
  readonly query: string;
  readonly owners: readonly CustomerDto[];
}

const initialState: CustomerEditState = { moving: null, query: '', owners: [] };

/**
 * Correct a customer's name or phone, or move one of their vehicles to its new owner after a sale.
 * Jobs keep the customer they were opened for; only future jobs follow the vehicle.
 */
export const CustomerEditStore = signalStore(
  withState(initialState),
  withRequestStatus(),
  withProps(() => ({
    _customers: inject(CustomerService),
    _transloco: inject(TranslocoService),
    _toast: inject(IbToastService),
  })),
  withMethods((store) => {
    const problem = (err: unknown): string => extractProblemMessage(err, store._transloco);

    return {
      startMove(vehicle: VehicleDto): void {
        patchState(store, { moving: vehicle, query: '', owners: [] }, clearRequestStatus());
      },
      stopMove(): void {
        patchState(store, { moving: null }, clearRequestStatus());
      },
      /** The vehicle's current owner is never offered as its new owner. switchMap keeps only the newest search. */
      findOwners: rxMethod<{ readonly term: string; readonly currentOwnerId: string }>(
        pipe(
          tap(({ term }) => patchState(store, { query: term })),
          pauseInTyping(({ term }) => term),
          switchMap(({ term, currentOwnerId }) => {
            if (!term.trim()) {
              patchState(store, { owners: [] });
              return EMPTY;
            }
            return store._customers.search(term).pipe(
              tapResponse({
                next: (found) => {
                  // Cancelled, or the box changed while this was on its way: the reply is stale.
                  if (store.moving() && store.query() === term) {
                    patchState(store, { owners: found.filter((c) => c.id !== currentOwnerId) });
                  }
                },
                error: (err: unknown) => patchState(store, setError(problem(err))),
              }),
            );
          }),
        ),
      ),
      /** Resolves the saved customer, or null when it could not be saved. */
      save(customer: CustomerDto, changes: CreateCustomerRequest): Promise<CustomerDto | null> {
        return trackRequest(store, problem, async () => {
          const updated = await firstValueFrom(store._customers.update(customer.id, changes));
          store._toast.show('success', store._transloco.translate('intake.customerSaved'));
          return { ...updated, vehicles: updated.vehicles.length > 0 ? updated.vehicles : customer.vehicles };
        });
      },
      /** Resolves true once the vehicle belongs to its new owner. */
      async moveTo(owner: CustomerDto): Promise<boolean> {
        const vehicle = store.moving();
        if (!vehicle || store.busy()) {
          return false;
        }
        const moved = await trackRequest(store, problem, async () => {
          await firstValueFrom(
            store._customers.updateVehicle(vehicle.id, {
              customerId: owner.id,
              registrationNumber: vehicle.registrationNumber,
              makeModel: vehicle.makeModel,
            }),
          );
          store._toast.show(
            'success',
            store._transloco.translate('intake.vehicleMoved', { registration: vehicle.registrationNumber, name: owner.name }),
          );
          return true;
        });
        return moved ?? false;
      },
    };
  }),
);
