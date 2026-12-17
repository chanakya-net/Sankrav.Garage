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

`protected-api-worker.js` also steps aside for every other origin, such as photo storage read links. Angular's worker would otherwise fetch them itself under `connect-src 'self'`, which fails with `504`, and it must never cache a signed link. The browser then loads them under the page's `img-src`.

## Shared-Phone Session Safety

- `AuthService` holds the session in a signal. `AuthStorage` keeps the "remember me" copy in IndexedDB (`sankrav-garage` database, `auth` store, key `remembered`) so the service worker can read it for Background Sync uploads (service workers cannot read Web Storage). Sessions without "remember me" stay in `sessionStorage`. A legacy `garage.auth.session.local` copy in `localStorage` is read once, moved to IndexedDB and deleted; if IndexedDB is unavailable the app falls back to `localStorage`.
- `session-record.ts`, `remembered-session.store.ts`, `core/storage/garage-idb.ts` and everything in `core/outbox/` except `outbox.service.ts` import nothing from Angular, because the service worker bundle (`garage-background-sync.js`) uses them too.
- Refresh tokens are single-use and rotate on every refresh. `RefreshCoordinator` serializes refreshes per user across tabs with the Web Lock `garage.auth.refresh:{userId}`, and the service worker must take the same lock.
- `AuthService.signOut()` synchronously clears signals, `localStorage` and `sessionStorage`, starts the IndexedDB session delete in the same tick, posts `SESSION_CLEARED` on the `sankrav-garage.auth.session` BroadcastChannel, and navigates to `/sign-in` before invoking `POST /api/auth/sign-out`. The service worker reads the session again before every request and never writes one back once it has seen `SESSION_CLEARED` or found the record gone.
- A session the service worker refreshed reaches open tabs as `SESSION_UPDATED` with `source: 'worker'`. Tabs adopt it only when it is the same device session (`isSameDevice`) and never save it again, so a signed-out tab cannot bring a session back.
- Any `401` on a non-auth `/api` endpoint immediately clears local state and redirects to `/sign-in`.
- Half-filled intake drafts are the only job data kept on the phone (`localStorage`, key `garage.intake-draft.v1.{userId}.{workshopId}`, see `core/jobs/intake-draft.storage.ts`). They are removed once the job opens, and `AuthService.clearLocalState()` removes every draft synchronously on sign-out, so the next person on a shared phone never sees them.

## Jobs: Retries & Two-Person Edits

- `POST /api/jobs` carries a `requestKey` made once per intake draft (`crypto.randomUUID()`), stored with the draft and reused on every retry, so a lost reply never opens a second job. Note ids are made the same way, once per note body, and reused on retry.
- Intake, status and assignment changes send `expectedRevision` = the revision on screen. A `409 Job.RevisionConflict` shows the person's edit and the server's `current` job side by side (`JobConflictDialogComponent`); they keep theirs or re-apply with `current.revision`. Nothing is overwritten silently. Status moves omit `delayReason` so they never reset a delay someone else set.
- Times are shown in the workshop's IANA zone from the API (`timeZone`), never the phone's zone. Delay reasons are tags next to the status, not statuses.

## Photos: Compression & Evidence (Stage 3)

- `core/photos/photo.worker.ts` compresses in a Web Worker with the browser's own decoder and encoder (`createImageBitmap` with `imageOrientation: 'from-image'`, `OffscreenCanvas.convertToBlob` JPEG). There is no third-party image library. The worker builds with `tsconfig.worker.json` (`webWorkerTsConfig`) and is excluded from `tsconfig.app.json`.
- `photo-pipeline.ts` is pure and unit-tested with fake decode/encode. It tries 2,560 px at quality 0.82, then 0.72 and 0.62, then 2,048 and 1,600 px, stepping down while the result is over 1.8 MB. If no step gets under 1.8 MB, it keeps the smallest result under the 2 MB hard limit. It makes a 480 px preview (≤200 KB), removes any APP1/APP13 block the encoder wrote (the server refuses them), and hashes the exact bytes it will send with SHA-256.
- `PhotoProcessor.capture(file, capturedAt, source)` is called the moment the person taps OK and runs **one compression at a time** (a 24 MP decode holds about 100 MB). While the photo screen is open, `startLocation()` keeps a `watchPosition` running, so a photo normally takes a fix up to 60 s old at once and is saved without waiting for the GPS. It waits for a new fix only when none is recent, and never past 10 s from the tap. It does not wait at all when the file has its own location or is from another time. A refusal while a photo waits saves it at once without a position; leaving the screen while a photo is still compressing or waiting keeps the watch running until that photo has its fix (still bounded by the 10 s). A crashed worker fails only what it held, and the next capture starts a new worker. Phones without `OffscreenCanvas` (Safari before 16.4) compress on the main thread with a plain `<canvas>` (`photo-main-thread.ts`, loaded only when needed).
- Evidence rules (`photo-evidence.ts`): the time and position in the file win (`File`). Otherwise the phone's clock and position fill in (`Device`); iPhone browsers remove location from photos taken in the page. The phone's current position is attached only when the photo's own time is within 10 minutes of the capture, so a week-old gallery photo never gets today's location. A gallery photo with no time of its own (HEIC, PNG, or a JPEG stripped by a chat app) gets no device location either, because it may be from any day; a camera photo with no time of its own was taken just now (`wantsDeviceFix`). A refused location permission still saves the photo, with `None`.
- `crypto.subtle` needs a secure context. Over plain `http://` on a LAN address the pipeline fails with `unsupported`; test on a phone through HTTPS or `localhost` port forwarding.
- `server.ts` sends `Permissions-Policy: geolocation=(self)`. Camera stays `()`, because capture uses the phone's own camera app through `<input type="file" capture>`.

## Phone Queue & Background Upload (Stage 3)

- **Save before send.** `OutboxService` (root) writes every photo and note to IndexedDB (`outbox` store keyed by item ID with an `owner` index of `{userId}:{workshopId}`, files in `outbox-files`) before the first attempt, then sends from there. Items belong to one person and one workshop; another person on the same phone neither sees nor sends them. If IndexedDB refuses the write (`withMemoryFallback`), the item is kept in memory and the bar says it will be lost if the app closes.
- **Same code in the page and the service worker.** `drainOutbox()` (`outbox-sender.ts`) is pure: store, transport, lock, network hints and clock are injected. The page drives it through `HttpClient`; the service worker's `sync` handler (`background-sync.worker.ts`, bundled by `scripts/finalize-service-worker.mjs` with `Bun.build` and loaded by `protected-api-worker.js` through `importScripts`) drives it through `fetch` with `ngsw-bypass` and `cache: 'no-store'`. Neither caches anything.
- **No double sends.** Each item is sent under the Web Lock `garage.outbox:{id}` taken with `ifAvailable`, and re-read inside the lock. The server's one-photo-per-ID rule and note IDs are the backstop. An item stays `waiting` while it is in flight, so a reload or a closed app sends it again.
- **Parallel, adaptive.** A photo saved while a run is going wakes the run (`WorkNotifier`), and it fills a free slot at once instead of waiting for the sends in flight. 2 uploads at once by default, 3 at most (4G), 1 on 2G or data saver. A timeout drops to 1; three successes in a row climb one step. Photos time out after 90 s, notes after 20 s.
- **Outcomes.** `200/201` removes the item and emits `sent$` (the photo and note stores merge the server's reply). A `401` stops the run and leaves everything waiting. No network, `408`, `425`, `429`, `5xx`, `Photo.BodyIncomplete` and `Photo.StorageUnavailable` retry after 10 s, 30 s, 2 min, then every 10 min. Any other answer marks the item `failed` with its code until someone retries or deletes it. `online`, `pageshow` and `visibilitychange` wake the queue and skip the back-off.
- **Background.** With "remember me", the page registers the Background Sync tag `garage-photo-upload` (Android Chrome) as soon as an item is saved, and again at start-up when items are waiting. So photos taken offline, or an app closed mid-upload, still upload in the background. The service worker refreshes only inside `garage.auth.refresh:{userId}`, the same lock as `RefreshCoordinator`, and never signs anyone out. After a refresh it writes the new tokens only if the stored session is still the same person's session on this device (`isSameDevice`), so a person who signed in meanwhile is never overwritten. `SESSION_CLEARED` stops every background run in progress, not only the latest. iPhone browsers have no Background Sync: items upload when the app is next opened, and the waiting bar asks people to keep the app open (`needsAppOpen`).
- **Sign-out** keeps the items on the phone and warns with the count first (`AppShellComponent.signOut`); the count includes photos still being prepared. They upload when the same person signs in again on that phone.
- The app asks for lasting storage (`navigator.storage.persist()`) at start.
- **Notes** go through the same queue: `JobDetailStore.addNote` resolves `true` once the note is safely on the phone, and the notes list shows queued notes as Waiting or Failed with retry and delete.

## Photo Screens (Stage 3)

- Intake photos are taken on the job screen right after the job opens: `JobIntakeStore` navigates to `/app/jobs/{id}?photos=intake`, which opens the Photos tab in guided mode (fuel gauge, front, right, back, left, damage; every step skippable). A photo needs a job ID, so the prompts cannot run before the job exists. Ending the guide removes the query parameter and keeps the tab.
- `JobPhotosComponent` uses hidden `<input type="file">` elements (`capture="environment"` for the camera, `multiple` for the gallery) opened by `ibButton` buttons. It warms the compression worker when it opens, so a first photo taken offline still compresses.
- **Categories.** The row on the Photos tab is **All · Outside · Damage · Fuel gauge · Other**, each with its count (photos on the phone and saved). A category filters the grid and is the kind a new photo is saved as. Under All, the app asks what the photos show (`untyped` dialog) before saving them; closing the dialog saves nothing. The pick remembers its job, and moving to another job (the component is reused) clears the pick, the folder, the prompt step and any error. The row keeps labels whole and scrolls sideways on narrow phones (`garage-scroll-segments`). `ScrollHintComponent` shows a faded edge with an arrow on the side that has more (right-to-left aware); tapping it scrolls, and a chosen half-hidden category scrolls fully into view.
- `JobPhotosStore` loads the list only when the Photos tab opens, renews viewing links 30 s before they expire (also for photos uploaded from this phone), and reloads at most once per 10 s when an image link fails. The photo viewer follows the open photo by ID, so it gets renewed links.
- `server.ts` proxies `/api` with a 15 s timeout, except photo uploads (`PUT /api/jobs/{jobId}/photos/{photoId}`), which get 120 s. That is longer than the phone's own 90 s, so a slow uplink can finish.
- Only advisers and above (`isDesk`) see the remove action. Removal asks for confirmation and is recorded in the job history.

## Shared Documents & Public Route Isolation (Stage 4)

- **Public `/d/` isolation**: Customer document links (`/d/{token}`, `/d/{token}/open`, `/d/{token}/pdf`) live completely outside the Angular SPA and service worker:
  1. `ngsw-config.json` excludes `!/d` and `!/d/**` from `navigationUrls`.
  2. `service-worker/protected-api-worker.js` bypasses `/d` and `/d/` requests alongside `/api/`.
  3. `src/server.ts` skips the SPA CSP/headers on `/d/` and proxies `/d`, `/d/**`, and `/api/**` document/PDF endpoints to the API with a 30 s timeout so API-owned strict no-JS CSP, `Cache-Control: no-store`, `X-Robots-Tag`, and `Referrer-Policy` headers pass through untouched.
- **Staff document screens**: `JobDocumentsComponent` + `JobDocumentsStore` live in the job detail's `Documents` tab. Staff pick photos and language, preview the intake receipt (always showing *"This is not an invoice"*), freeze immutable versions using an idempotent `requestKey`, download PDFs for print/screen (kept out of the share sheet), and create/share/resend/revoke links via `JobDocumentSharePanelComponent`. Sharing always shows the access-code email notice before handing off only the link URL (`navigator.share` with Copy Link fallback), and revoking warns that already-downloaded copies cannot be recalled.
- **Workshop document defaults**: `DocumentSettingsComponent` (Owner-only on the Staff screen) edits `linkDefaultDays` (1–60), `deleteAfterDeliveryDefault`, and `deleteAfterDeliveryDays` via `GET`/`PUT /api/workshop/document-settings`.
