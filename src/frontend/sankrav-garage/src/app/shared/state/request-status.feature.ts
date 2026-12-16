import { computed } from '@angular/core';
import { type WritableStateSource, patchState, signalStoreFeature, withComputed, withState } from '@ngrx/signals';

/** Where the store's last command stands. An error carries the message already translated for the screen. */
export type RequestStatus = 'idle' | 'pending' | 'fulfilled' | { readonly error: string };

export interface RequestStatusState {
  readonly requestStatus: RequestStatus;
}

/** Adds `busy` and `errorMessage` to a store; pair with the state updaters below in `patchState`. */
export function withRequestStatus() {
  return signalStoreFeature(
    withState<RequestStatusState>({ requestStatus: 'idle' }),
    withComputed(({ requestStatus }) => ({
      busy: computed(() => requestStatus() === 'pending'),
      errorMessage: computed(() => {
        const status = requestStatus();
        return typeof status === 'object' ? status.error : null;
      }),
    })),
  );
}

export function setPending(): RequestStatusState {
  return { requestStatus: 'pending' };
}

export function setFulfilled(): RequestStatusState {
  return { requestStatus: 'fulfilled' };
}

export function setError(error: string): RequestStatusState {
  return { requestStatus: { error } };
}

export function clearRequestStatus(): RequestStatusState {
  return { requestStatus: 'idle' };
}

/**
 * Runs one command with its request status kept on the store: pending while it runs, then fulfilled or the
 * error message. Resolves the command's result, or null when it failed.
 */
export async function trackRequest<T>(
  store: WritableStateSource<RequestStatusState>,
  describeError: (err: unknown) => string,
  work: () => Promise<T>,
): Promise<T | null> {
  patchState(store, setPending());
  try {
    const result = await work();
    patchState(store, setFulfilled());
    return result;
  } catch (err: unknown) {
    patchState(store, setError(describeError(err)));
    return null;
  }
}
