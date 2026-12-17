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
 *
 * `isCurrent` is asked once the command settles: when it says the store has moved on (another job or workshop is
 * shown), the answer is dropped before it touches the request status, so a late success or failure never clears
 * `busy` or shows an error that belongs to something no longer on screen. A dropped answer resolves null.
 */
export async function trackRequest<T>(
  store: WritableStateSource<RequestStatusState>,
  describeError: (err: unknown) => string,
  work: () => Promise<T>,
  isCurrent: () => boolean = () => true,
): Promise<T | null> {
  patchState(store, setPending());
  try {
    const result = await work();
    if (!isCurrent()) {
      return null;
    }
    patchState(store, setFulfilled());
    return result;
  } catch (err: unknown) {
    if (isCurrent()) {
      patchState(store, setError(describeError(err)));
    }
    return null;
  }
}
