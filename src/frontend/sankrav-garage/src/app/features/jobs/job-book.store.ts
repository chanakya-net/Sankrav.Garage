import { computed, inject } from '@angular/core';
import { type ParamMap, ActivatedRoute, Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { patchState, signalStore, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { tapResponse } from '@ngrx/operators';
import { debounce, distinctUntilChanged, pipe, scan, switchMap, tap, timer } from 'rxjs';
import {
  ACTIVE_JOB_STATUSES,
  JOB_WORK_STATUSES,
  type JobBookDto,
  type JobSummaryDto,
  type JobWorkStatus,
} from '../../core/api/jobs.contracts';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { JobService } from '../../core/jobs/job.service';

export type StatusFilter = 'active' | 'all' | JobWorkStatus;

export interface JobBookFilters {
  readonly search: string;
  readonly statusFilter: StatusFilter;
  readonly assignedToMe: boolean;
}

interface JobBookState extends JobBookFilters {
  readonly book: JobBookDto | null;
  readonly loading: boolean;
  readonly errorMessage: string | null;
}

const SEARCH_DEBOUNCE_MS = 200;

const NO_WORKSHOP_SEEN: { readonly previous: string | null; readonly current: string | null } = {
  previous: null,
  current: null,
};

export const DEFAULT_JOB_BOOK_FILTERS: JobBookFilters = { search: '', statusFilter: 'active', assignedToMe: false };

const initialState: JobBookState = { ...DEFAULT_JOB_BOOK_FILTERS, book: null, loading: false, errorMessage: null };

export function parseStatusFilter(raw: string | null): StatusFilter {
  if (raw === 'all') {
    return 'all';
  }
  return raw !== null && (JOB_WORK_STATUSES as readonly string[]).includes(raw) ? (raw as JobWorkStatus) : 'active';
}

function filtersFromUrl(params: ParamMap): JobBookFilters {
  return {
    assignedToMe: params.get('mine') === '1',
    statusFilter: parseStatusFilter(params.get('status')),
    search: params.get('q') ?? '',
  };
}

/**
 * The job book for the active workshop. Provided by the job book screen, so it lives as long as the screen.
 * Filters live in the address bar too, so a refresh or the back button shows the same list.
 */
export const JobBookStore = signalStore(
  withState(initialState),
  withProps(() => ({
    _jobsApi: inject(JobService),
    _auth: inject(AuthService),
    _transloco: inject(TranslocoService),
    _router: inject(Router),
    _route: inject(ActivatedRoute),
  })),
  withComputed(({ book, search, statusFilter, assignedToMe }) => ({
    jobs: computed<readonly JobSummaryDto[]>(() => book()?.jobs ?? []),
    timeZone: computed(() => book()?.timeZone),
    isFiltered: computed(() => search().trim().length > 0 || statusFilter() !== 'active' || assignedToMe()),
    query: computed(() => {
      const filter = statusFilter();
      return {
        statuses: filter === 'all' ? undefined : filter === 'active' ? ACTIVE_JOB_STATUSES : [filter],
        assigned: assignedToMe() ? ('me' as const) : undefined,
        search: search(),
      };
    }),
  })),
  withMethods((store) => ({
    /** switchMap drops the reply for an older filter, so a slow request never overwrites a newer list. */
    load: rxMethod<void>(
      pipe(
        switchMap(() => {
          patchState(store, { loading: true });
          return store._jobsApi.list(store.query()).pipe(
            tapResponse({
              next: (book) => patchState(store, { book, loading: false, errorMessage: null }),
              error: (err: unknown) =>
                patchState(store, { loading: false, errorMessage: extractProblemMessage(err, store._transloco) }),
            }),
          );
        }),
      ),
    ),
    _writeUrl(): void {
      const search = store.search().trim();
      void store._router.navigate([], {
        relativeTo: store._route,
        replaceUrl: true,
        queryParams: {
          mine: store.assignedToMe() ? '1' : null,
          status: store.statusFilter() === 'active' ? null : store.statusFilter(),
          q: search.length > 0 ? search : null,
        },
      });
    },
  })),
  withMethods((store) => ({
    /** Change the filters, show them in the address bar and load the matching list. */
    applyFilters(filters: Partial<JobBookFilters>): void {
      patchState(store, filters);
      store._writeUrl();
      store.load();
    },
    /** Typing updates the box at once and searches once the person pauses. Clearing it searches straight away. */
    searchTyped: rxMethod<string>(
      pipe(
        tap((search) => patchState(store, { search })),
        debounce((search) => timer(search.trim() ? SEARCH_DEBOUNCE_MS : 0)),
        // No distinctUntilChanged: Clear and a workshop switch reset the search without passing through here,
        // so the same word typed again afterwards must still load.
        tap(() => {
          store._writeUrl();
          store.load();
        }),
      ),
    ),
    /** Another workshop's list and filters mean nothing in this one. */
    _watchWorkshop: rxMethod<string | null>(
      pipe(
        distinctUntilChanged(),
        scan((seen, current) => ({ previous: seen.current, current }), NO_WORKSHOP_SEEN),
        tap(({ previous, current }) => {
          patchState(store, previous !== null ? { ...initialState } : { book: null, errorMessage: null });
          if (current) {
            store.load();
          }
        }),
      ),
    ),
  })),
  withHooks({
    onInit(store) {
      patchState(store, filtersFromUrl(store._route.snapshot.queryParamMap));
      store._watchWorkshop(store._auth.activeWorkshopId);
    },
  }),
);
