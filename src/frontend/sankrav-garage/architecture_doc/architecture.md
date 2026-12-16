# Sankrav Garage Frontend — Architecture

Scope: `src/frontend/sankrav-garage/`. Commands: [README](README.md). Backend peer: [Backend Architecture](../../backend/sankrav-garage/architecture_doc/architecture.md).

## Boundaries & UI Stack

- Standalone Angular components with `ChangeDetectionStrategy.OnPush`, signals, and zoneless change detection.
- UI primitives come from `@spartan-ng/brain` on `@angular/cdk`, styled with Tailwind CSS v4 (`.postcssrc.json` + `src/styles.css`) and `@lucide/angular` standalone icons.
- Mobile-first phone layout (`360x800`) with `44px` minimum touch targets (`--sg-touch-min`) and safe-area bottom navigation.
- All user-visible strings route through Transloco (`public/assets/i18n/*.json`), guarded by `i18n-coverage.spec.ts` across all 9 locales (`en-IN`, `hi-IN`, `ta-IN`, `te-IN`, `bn-IN`, `ml-IN`, `kn-IN`, `mr-IN`, `gu-IN`).

## State Management (NgRx SignalStore)

- Feature state lives in `@ngrx/signals` SignalStores, one per screen, provided in that screen's `providers` so it is created and destroyed with it: `JobBookStore`, `JobDetailStore`, `JobIntakeStore`, `CustomerPickerStore`, `CustomerEditStore`, `StaffStore`. Child components of a screen (job notes, ageing setting) inject the screen's store rather than passing callbacks up.
- Store state is protected (`patchState` only inside the store); components read signals and call store methods. Forms stay as Angular reactive forms in components and hand plain values to the store.
- Data services (`JobService`, `CustomerService`, `WorkshopService`) return cold `Observable`s. Stores consume them with `rxMethod` and pick the flattening operator for the intent: `switchMap` for loads and searches (a newer request cancels the older one), `exhaustMap` for saves a second tap must not repeat, `concatMap` for staff changes that must reach the server in order. `tapResponse` (`@ngrx/operators`) keeps the pipeline alive after an error.
- Commands whose result the screen needs (clear a form, emit the picked vehicle) are `async` store methods resolving a value or `null`; `shared/state/request-status.feature.ts` (`withRequestStatus`, `trackRequest`) gives those stores `busy` and `errorMessage`.
- Stores watch `AuthService.activeWorkshopId` (changes only on a workshop switch, not on token refresh) and reset their state when it changes, so one workshop's list or filters never show in another.
- The job's history uses Angular's `rxResource`; route parameters reach components as signal inputs (`withComponentInputBinding`).
- `AuthService` stays a root signal service: it owns tokens, refresh coordination and cross-tab broadcast, and its synchronous sign-out clearing is a security invariant.

## Service Worker & Protected API Isolation

`/api` responses are never cached by the service worker through three independent layers:
1. `ngsw-config.json` defines no `dataGroups` and excludes `!/api/**` from `navigationUrls`.
2. `scripts/finalize-service-worker.mjs` wraps Angular's generated worker with `service-worker/protected-api-worker.js`, which intercepts `/api/` fetch events with `event.stopImmediatePropagation()` before Angular's worker runs and deletes any `:data:` caches on activate.
3. `authInterceptor` attaches `ngsw-bypass: true` to every `/api` request.

## Shared-Phone Session Safety

- `AuthService` holds the session in a signal. `AuthStorage` persists it in `localStorage` when the person chose "remember me" and in `sessionStorage` otherwise. Stage 3 moves the "remember me" copy to IndexedDB so the service worker can read it for Background Sync photo uploads (service workers cannot read Web Storage).
- Refresh tokens are single-use and rotate on every refresh. `RefreshCoordinator` serializes refreshes per user across tabs with the Web Lock `garage.auth.refresh:{userId}`, and the service worker must take the same lock.
- `AuthService.signOut()` synchronously clears signals, `localStorage` and `sessionStorage` and navigates to `/sign-in` before invoking `POST /api/auth/sign-out`.
- Any `401` on a non-auth `/api` endpoint immediately clears local state and redirects to `/sign-in`.
- Half-filled intake drafts are the only job data kept on the phone (`localStorage`, key `garage.intake-draft.v1.{userId}.{workshopId}`, see `core/jobs/intake-draft.storage.ts`). They are removed once the job opens, and `AuthService.clearLocalState()` removes every draft synchronously on sign-out, so the next person on a shared phone never sees them.

## Jobs: Retries & Two-Person Edits

- `POST /api/jobs` carries a `requestKey` made once per intake draft (`crypto.randomUUID()`), stored with the draft and reused on every retry, so a lost reply never opens a second job. Note ids are made the same way, once per note body, and reused on retry.
- Intake, status and assignment changes send `expectedRevision` = the revision on screen. A `409 Job.RevisionConflict` shows the person's edit and the server's `current` job side by side (`JobConflictDialogComponent`); they keep theirs or re-apply with `current.revision`. Nothing is overwritten silently. Status moves omit `delayReason` so they never reset a delay someone else set.
- Times are shown in the workshop's IANA zone from the API (`timeZone`), never the phone's zone. Delay reasons are tags next to the status, not statuses.
