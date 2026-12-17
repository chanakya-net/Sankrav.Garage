import { inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { EMPTY, type MonoTypeOperatorFunction, debounce, firstValueFrom, pipe, switchMap, tap, timer } from 'rxjs';
import type { CustomerDto, VehicleDto } from '../../../core/api/jobs.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { CustomerService } from '../../../core/customers/customer.service';
import {
  clearRequestStatus,
  setError,
  trackRequest,
  withRequestStatus,
} from '../../../shared/state/request-status.feature';

export type PickerMode = 'search' | 'newCustomer' | 'phoneMatches' | 'newVehicle' | 'editCustomer';

export const SEARCH_DEBOUNCE_MS = 200;

interface CustomerPickerState {
  readonly mode: PickerMode;
  readonly query: string;
  readonly results: readonly CustomerDto[];
  readonly searched: boolean;
  readonly phoneMatches: readonly CustomerDto[];
  readonly vehicleOwner: CustomerDto | null;
  readonly editTarget: CustomerDto | null;
}

const initialState: CustomerPickerState = {
  mode: 'search',
  query: '',
  results: [],
  searched: false,
  phoneMatches: [],
  vehicleOwner: null,
  editTarget: null,
};

/** The last ten digits, so "+91 98765 43210" and "9876543210" match either way. */
export function lastDigits(phone: string): string {
  return phone.replace(/\D/g, '').slice(-10);
}

/** Wait for a pause in typing; a cleared box acts at once. */
export function pauseInTyping<T>(termOf: (value: T) => string): MonoTypeOperatorFunction<T> {
  return debounce((value: T) => timer(termOf(value).trim() ? SEARCH_DEBOUNCE_MS : 0));
}

/** Step 1 of intake: find or add the customer and vehicle. Shared-phone customers are never merged. */
export const CustomerPickerStore = signalStore(
  withState(initialState),
  withRequestStatus(),
  withProps(() => ({ _customers: inject(CustomerService), _transloco: inject(TranslocoService) })),
  withMethods((store) => ({
    _problem: (err: unknown): string => extractProblemMessage(err, store._transloco),
    showNewVehicle(owner: CustomerDto): void {
      patchState(store, { vehicleOwner: owner, mode: 'newVehicle' }, clearRequestStatus());
    },
    showNewCustomer(): void {
      patchState(store, { mode: 'newCustomer' }, clearRequestStatus());
    },
    showEditCustomer(customer: CustomerDto): void {
      patchState(store, { editTarget: customer, mode: 'editCustomer' }, clearRequestStatus());
    },
    backToSearch(): void {
      patchState(store, { mode: 'search' }, clearRequestStatus());
    },
  })),
  withMethods((store) => {
    /** switchMap: only the newest search may fill the list. A refresh skips the typing pause. */
    const runSearch = rxMethod<{ readonly term: string; readonly now?: boolean }>(
      pipe(
        tap(({ term }) => patchState(store, { query: term })),
        debounce(({ term, now }) => timer(now || !term.trim() ? 0 : SEARCH_DEBOUNCE_MS)),
        switchMap(({ term }) => {
          if (!term.trim()) {
            patchState(store, { results: [], searched: false });
            return EMPTY;
          }
          return store._customers.search(term).pipe(
            tapResponse({
              next: (results) => patchState(store, { results, searched: true }, clearRequestStatus()),
              error: (err: unknown) => patchState(store, setError(store._problem(err))),
            }),
          );
        }),
      ),
    );
    return {
      search(term: string): void {
        runSearch({ term });
      },
      customerSaved(customer: CustomerDto): void {
        patchState(store, (state) => ({
          results: state.results.map((c) => (c.id === customer.id ? customer : c)),
          mode: 'search' as const,
        }));
      },
      /** A moved vehicle changes two customers' lists; search again so both show it where it now belongs. */
      vehicleMoved(): void {
        store.backToSearch();
        runSearch({ term: store.query(), now: true });
      },
      useExisting(customer: CustomerDto): void {
        patchState(store, { results: [customer], searched: true, query: customer.phone, mode: 'search' }, clearRequestStatus());
        if (customer.vehicles.length === 0) {
          store.showNewVehicle(customer);
        }
      },
    };
  }),
  withMethods((store) => {
    const create = async (name: string, phone: string, email: string | null): Promise<void> => {
      const customer = await firstValueFrom(store._customers.create({ name, phone, email }));
      patchState(store, { phoneMatches: [] });
      store.showNewVehicle(customer);
    };
    return {
      /** Before creating, look up the phone and show existing customers first. Staff decide; no auto-merge. */
      async submitCustomer(name: string, phone: string, email: string | null = null): Promise<void> {
        if (store.busy()) {
          return;
        }
        await trackRequest(store, store._problem, async () => {
          const found = await firstValueFrom(store._customers.search(lastDigits(phone) || phone));
          const matches = found.filter((c) => lastDigits(c.phone) === lastDigits(phone));
          if (matches.length > 0) {
            patchState(store, { phoneMatches: matches, mode: 'phoneMatches' });
            return;
          }
          await create(name, phone, email);
        });
      },
      async createAnyway(name: string, phone: string, email: string | null = null): Promise<void> {
        if (!store.busy()) {
          await trackRequest(store, store._problem, () => create(name, phone, email));
        }
      },
      /** Resolves the new vehicle with its owner, or null when it could not be added. */
      async addVehicle(
        registrationNumber: string,
        makeModel: string | null,
      ): Promise<{ customer: CustomerDto; vehicle: VehicleDto } | null> {
        const owner = store.vehicleOwner();
        if (!owner || store.busy()) {
          return null;
        }
        return trackRequest(store, store._problem, async () => {
          const vehicle = await firstValueFrom(
            store._customers.addVehicle({ customerId: owner.id, registrationNumber, makeModel }),
          );
          return { customer: { ...owner, vehicles: [...owner.vehicles, vehicle] }, vehicle };
        });
      },
    };
  }),
);
