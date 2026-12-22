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

`/api` responses, and the customer pages under `/d/` and `/a/`, are never cached by the service worker. For `/api` there are three independent layers:
1. `ngsw-config.json` defines no `dataGroups` and excludes `!/api/**` from `navigationUrls`.
2. `scripts/finalize-service-worker.mjs` wraps Angular's generated worker with `service-worker/protected-api-worker.js`, which intercepts `/api/` fetch events with `event.stopImmediatePropagation()` before Angular's worker runs and deletes any `:data:` caches on activate.
3. `authInterceptor` attaches `ngsw-bypass: true` to every `/api` request.

`protected-api-worker.js` also steps aside for every other origin, such as photo storage read links. Angular's worker would otherwise fetch them itself under `connect-src 'self'`, which fails with `504`, and it must never cache a signed link. The browser then loads them under the page's `img-src`.

## Sign-in through Sankrav Account

All Garage front-ends share one confidential registration per environment. Only the backend loads the
five credentials for code exchange, invitations, status, signals and event delivery. Receivers live on a
separate API listener, which is never published itself.

In Azure Dev, Garage and Identity communicate over public HTTPS addresses only, so `server.ts` also answers on
`RECEIVER_ORIGIN`. The network for production is not decided yet. On that host it
passes `POST` and `HEAD` for the two exact delivery paths to `RECEIVER_TARGET` and returns 404 for everything
else. The public host always refuses `/internal/`. The API still checks HTTPS, host, credential and signature.
The rules live in `src/proxy-edge.ts` and are unit tested.

- The PWA asks `/api/identity/bootstrap` for the portal origin and antiforgery token. Each start creates
  a random tab secret in session storage and submits only its digest. The callback belongs to the API.
  The return page consumes the secret once, then asks the API to complete sign-in. Only HTTPS navigation
  to the supplied portal origin is accepted.
- The entry helper removes invitation fragments and app attempt parameters before Angular starts.
  A join grants only membership. The browser then starts an ordinary sign-in, which opens the joined
  workshop. Account usually completes it without asking again. An app start binds its attempt, then uses the
  same identity pipeline with a channel return. That result can open a same-origin verified link only.
  A five-second, path-bound cookie with no credential marks the first automatic verified-link attempt.
  If the browser handles that attempt, the edge returns 204 and clears the cookie, leaving a manual
  return link on the originating page. Direct and manual visits show a fallback that discards the fragment
  without reading it. No app session is installed in the PWA.
- Identity routes are excluded from the service worker's navigation handling and from HTTP storage.
  Front-end checks guide the user through workshop selection, setup or two-step verification. The API
  enforces all membership and Owner rules. Shared-phone mode forces fresh authentication and disables
  persistent sessions. On shared devices, queued uploads and drafts are cleared before installing a
  session and on sign-out. After a shared invitation, a fresh sign-in is required
  before a session is issued. The workshop form survives the Owner verification redirect in this tab for
  up to 30 minutes, scoped to the same person and device mode. Creation and sign-out erase the draft.

### Guided Owner verification

`session.ownerVerified` tells the browser whether Account verified a second factor for this session.
Workshop roles still come from the membership list. On a weak session, Create workshop or selecting
an Owner membership starts `/api/identity/start` with `requireMfa: true` in this tab. The same flow runs
once on a server refusal, including sign-in to a sole Owner workshop. The fresh-authentication and shared
device flags stay independent. Account can reuse a recent primary sign-in and take the owner straight to
authenticator setup or an existing challenge.

`OwnerVerification` records the intended operation with the tab secret. Completion consumes the attempt
before contacting the API. The action has a five-minute deadline and requires the same person, matching
device mode and verified MFA. A saved form alone never triggers a write. Create uses a unique request key
that stays stable while retrying identical details. If membership appeared during verification, the user
chooses a workshop instead. A switch rechecks the workshop, member and Owner role. Late create responses
cannot replace another session family. Cancellation or failure returns the owner to editable workshop
details or the chooser. A later retry always requires an explicit action.

## Shared-Phone Session Safety

- `AuthService` holds the session in a signal. `AuthStorage` keeps the "remember me" copy in IndexedDB (`sankrav-garage` database, `auth` store, key `remembered`) so the service worker can read it for Background Sync uploads (service workers cannot read Web Storage). Sessions without "remember me" stay in `sessionStorage`. A legacy `garage.auth.session.local` copy in `localStorage` is read once, moved to IndexedDB and deleted; if IndexedDB is unavailable the app falls back to `localStorage`.
- `session-record.ts`, `remembered-session.store.ts`, `core/storage/garage-idb.ts` and everything in `core/outbox/` except `outbox.service.ts` import nothing from Angular, because the service worker bundle (`garage-background-sync.js`) uses them too.
- Refresh tokens are single-use and rotate on every refresh. `RefreshCoordinator` serializes refreshes per user across tabs with the Web Lock `garage.auth.refresh:{userId}`, and the service worker must take the same lock.
- `AuthService.signOut()` synchronously clears signals, `localStorage` and `sessionStorage`, starts the IndexedDB session delete in the same tick, posts `SESSION_CLEARED` on the `sankrav-garage.auth.session` BroadcastChannel, and persists only an opaque sign-out capability for automatic retry. It navigates to `/sign-in` before invoking `POST /api/auth/sign-out`. The service worker reads the session again before every request and never writes one back once it has seen `SESSION_CLEARED` or found the record gone.
- A session the service worker refreshed reaches open tabs as `SESSION_UPDATED` with `source: 'worker'`. Tabs adopt it only when it is the same device session (`isSameDevice`) and never save it again, so a signed-out tab cannot bring a session back.
- A protected request receiving 401 attempts one refresh and retries only in the same session family and workshop.
  A refused refresh ends the session. A 503 pauses sign-in, keeps drafts and queued work and retries with
  backoff. Reads can retry automatically. Writes are left to the owning flow so non-idempotent changes
  are never replayed by the interceptor. Background refresh outages leave uploads waiting and never open a browser.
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
- **Outcomes.** `200/201` removes the item and emits `sent$` (the photo and note stores merge the server's reply). A `401` stops the run and leaves everything waiting. No network, `408`, `425`, `429`, `5xx`, `Photo.BodyIncomplete`, `Photo.StorageUnavailable` and `409 Concurrency.Conflict` (database lock contention) retry after 10 s, 30 s, 2 min, then every 10 min. Any other answer marks the item `failed` with its code until someone retries or deletes it. `online`, `pageshow` and `visibilitychange` wake the queue and skip the back-off.
- **Background.** With "remember me", the page registers the Background Sync tag `garage-photo-upload` (Android Chrome) as soon as an item is saved, and again at start-up when items are waiting. So photos taken offline, or an app closed mid-upload, still upload in the background. The service worker refreshes only inside `garage.auth.refresh:{userId}`, the same lock as `RefreshCoordinator`, and never signs anyone out. After a refresh it writes the new tokens only if the stored session is still the same person's session on this device (`isSameDevice`), so a person who signed in meanwhile is never overwritten. `SESSION_CLEARED` stops every background run in progress, not only the latest. iPhone browsers have no Background Sync: items upload when the app is next opened, and the waiting bar asks people to keep the app open (`needsAppOpen`).
- **Personal-device sign-out** keeps the items on the phone and warns with the count first (`AppShellComponent.signOut`); the count includes photos still being prepared. They upload when the same person signs in again on that phone.
- The app asks for lasting storage (`navigator.storage.persist()`) at start.
- **Notes** go through the same queue: `JobDetailStore.addNote` resolves `true` once the note is safely on the phone, and the notes list shows queued notes as Waiting or Failed with retry and delete.

## Photo Screens (Stage 3)

- Intake stays local through details, optional photos and the required rough estimate. The first Next allocates a request key. The photo component skips server reads for the draft. IndexedDB stores compressed photos under the draft target with state `draft`, which neither foreground nor background senders claim. After a confirmed POST, one IndexedDB transaction assigns the job ID and marks the batch waiting. A lost response keeps the amount, selection, and request key frozen for explicit retry. Changing the vehicle, discarding the draft or signing out removes staged photos.
- The new job opens on Documents with `?share=intake`. Saving a receipt or leaving Documents clears the shortcut. Active uploads delay the first receipt. Failed photos remain in Photos for review. The first receipt uses the selected photos and language. Share uses the displayed customer email and workshop link defaults. Without an email the normal link form opens. The browser hands the URL to the native share sheet, with manual Share and Copy available if the browser lacks support or user activation expires. The older `?photos=intake` route still guides capture on an existing job.
- `JobPhotosComponent` uses hidden `<input type="file">` elements (`capture="environment"` for the camera, `multiple` for the gallery) opened by `ibButton` buttons. It warms the compression worker when it opens, so a first photo taken offline still compresses.
- **Categories.** The row on the Photos tab is **All · Outside · Damage · Fuel gauge · Other**, each with its count (photos on the phone and saved). A category filters the grid and is the kind a new photo is saved as. Under All, the app asks what the photos show (`untyped` dialog) before saving them; closing the dialog saves nothing. The pick remembers its job, and moving to another job (the component is reused) clears the pick, the folder, the prompt step and any error. The row keeps labels whole and scrolls sideways on narrow phones (`garage-scroll-segments`). `ScrollHintComponent` shows a faded edge with an arrow on the side that has more (right-to-left aware); tapping it scrolls, and a chosen half-hidden category scrolls fully into view.
- `JobPhotosStore` loads the list only when the Photos tab opens, renews viewing links 30 s before they expire (also for photos uploaded from this phone), and reloads at most once per 10 s when an image link fails. The photo viewer follows the open photo by ID, so it gets renewed links.
- `server.ts` proxies `/api` with a 15 s timeout, except photo uploads (`PUT /api/jobs/{jobId}/photos/{photoId}`), which get 120 s. That is longer than the phone's own 90 s, so a slow uplink can finish. Routes that may render a PDF before answering get 30 s: document and `/pdf` routes, the customer pages, and the Stage 5 writes `POST /api/jobs/{jobId}/estimates`, `/completion` and `/delivery` (delivery makes a completion summary first when none exists). The path rules live in `src/proxy-routes.ts` and are unit tested.
- Only advisers and above (`isDesk`) see the remove action. Removal asks for confirmation and is recorded in the job history.

## Shared Documents & Public Route Isolation (Stage 4)

- **Public `/d/` isolation**: Customer document links (`/d/{token}`, `/d/{token}/open`, `/d/{token}/pdf`) live completely outside the Angular SPA and service worker:
  1. `ngsw-config.json` excludes `!/d` and `!/d/**` from `navigationUrls`.
  2. `service-worker/protected-api-worker.js` bypasses `/d` and `/d/` requests alongside `/api/`.
  3. `src/server.ts` skips the SPA CSP/headers on `/d/` and proxies `/d`, `/d/**`, and `/api/**` document/PDF endpoints to the API with a 30 s timeout so API-owned strict no-JS CSP, `Cache-Control: no-store`, `X-Robots-Tag`, and `Referrer-Policy` headers pass through untouched.
- **Staff document screens**: `JobDocumentsComponent` + `JobDocumentsStore` live in the job detail's `Documents` tab. Staff pick photos and language, preview the intake receipt (always showing *"This is not an invoice"*), freeze immutable versions using an idempotent `requestKey`, download PDFs for print/screen (kept out of the share sheet), and create/share/resend/revoke links via `JobDocumentSharePanelComponent`. Sharing always shows the access-code email notice before handing off only the link URL (`navigator.share` with Copy Link fallback), and revoking warns that already-downloaded copies cannot be recalled.
- **Workshop document defaults**: `DocumentSettingsComponent` (Owner-only on the Staff screen) edits `linkDefaultDays` (1–60), `deleteAfterDeliveryDefault`, and `deleteAfterDeliveryDays` via `GET`/`PUT /api/workshop/document-settings`.

## Estimates, Work and Handover (Stage 5)

- **Customer approval pages `/a/`**: like `/d/`, they live outside the SPA. `ngsw-config.json` excludes `!/a` and `!/a/**` from `navigationUrls`; `protected-api-worker.js` bypasses `/a` and `/a/*`; `src/server.ts` (`isCustomerPage`) skips the SPA headers and proxies them to the API untouched.
- **Staff-browser marker**: `core/auth/staff-browser-marker.ts` sets the cookie `sg_staff_signed_in=1` (`Path=/`, `SameSite=Lax`, `Secure` on HTTPS, no secret) whenever `AuthStorage` saves or finds a session, and `AuthStorage.clearSession()` removes it synchronously on sign-out. It lives as long as the session: `Max-Age` of one year for a "remember me" sign-in, a session cookie (no `Max-Age`, gone when the browser closes) otherwise. `AuthService.bootstrapSession()` clears it when it finds no session, so a marker never outlives the sign-in it stood for. The API refuses customer answers from a browser that carries it, so staff cannot approve on the customer's behalf from a workshop phone. It is `SameSite=Lax`, not `Strict`, because the approval link is opened from an email app: that first `GET /a/{token}` is a cross-site top-level navigation, which a `Strict` cookie would not be sent on. `Lax` still keeps it off cross-site sub-requests and POSTs.
- **Money on the phone**: `core/money/money.ts` uses BigInt only (quantities as thousandths, amounts as paise), rounds each line half away from zero, and formats rupees with Indian grouping. `money.spec.ts` reads `src/contracts/money-v1.json`, the same file the .NET tests read.
- **Work complete**. Freeze the job as soon as a completion response arrives. Only Owners and Managers can move it back to In progress when the server offers that move. Delivery requires a current completion and keeps the saved bill. Staff can still view evidence and manage existing document links. After delivery or cancellation, notes are available and photos remain read-only.
- **Work tab**: `JobWorkComponent` + `JobWorkStore` (job detail, `Work` tab) with `JobLineFormComponent`, `JobWorkApprovalsComponent` and `JobWorkHandoverComponent`. Every write returns the whole `JobWorkDto`; the server's `permissions` decide what is shown, including whether prices appear. A failed write reloads the tab. Estimate and completion keep their `requestKey` until the server answers, and work entries keep their `entryId`, so retries never duplicate. When a write moves the job revision past the page's copy, the page reloads so intake and status edits use the new revision. Use on declined work asks for confirmation and sends `confirmDeclined`. A write belongs to the job and workshop shown when it started (`JobWorkStore` keeps a view epoch, bumped when another job opens or the workshop changes): its late answer, success or failure, is dropped before it touches the busy flag, the error banner, blocked lines or the quiet reload (`trackRequest`'s optional `isCurrent` check). A removal or a use on declined work confirmed after another job opened is not sent. Each `load` also takes a load token: a load cut short by a newer one, even a reload of the same job, never patches the tab, so a cancelled favourites request cannot blank the list while the newer load is on its way. The line form needs a description and unit that are not just spaces (trimmed, with inline errors and `aria-invalid`).
  - **Loads and writes.** `load(jobId)` drops a load still on its way (switchMap-style, through `_cancelLoad`), so a slow answer for the previous job never lands; any write answer for a job the tab no longer shows is ignored. A second tap while a write is pending is ignored (and the buttons are disabled through `busy`). When the active workshop changes the store resets to empty.
  - **Request keys.** A failed estimate or completion reloads the tab quietly and keeps its `requestKey`, so retrying the same inputs is idempotent. The key is tied to its inputs (job, revision and language; for completion also the difference reason and bill number): when they change, a new key is made, because the server answers a reused key with a different body with `409 Job.RequestKeyReused`.
  - **Estimates.** "Make estimate" shows whenever the lines waiting for approval are not exactly the lines the latest estimate asked about (`approvalLineIds`) as they are now: no estimate yet, the latest was answered, or since it was made a waiting line was added, changed or removed, or an asked line stopped waiting (became not priced or covered), answered or not (judged as equal ID sets plus `line.updatedAt` against `estimate.createdAt`). An unanswered estimate whose lines all stopped waiting is out of date too, so a new one replaces it. An answer recorded by staff sends a decision, and an optional note, for exactly the lines that estimate asked about; when the lines moved on since, recording, sending and re-sending are replaced by a hint to make a new estimate, and an open record form closes. The record form (name, method, choices, notes, evidence) is cleared whenever the job, the answerable estimate or whether its lines still match changes, so it never reopens against v2 with v1's choices armed. "Make estimate" and the reason the link cannot be sent (no email, unusable phone) show only to people with `canSendForApproval`, which the server withholds from mechanics with prices hidden (they get 403 `Approval.PricesHidden`).
  - **Completion refused.** When completion answers `Completion.LinesNeedApproval`, the `lineIds` in the problem body are kept in `blockedLineIds` and those lines are outlined with a warning until the next successful write or completion attempt.
  - **Permissions.** Making an estimate, emailing and re-sending an approval link all follow `permissions.canSendForApproval` (false for mechanics when the owner hides prices; the server answers `Approval.PricesHidden` otherwise). The evidence note and each item note are capped at 200 characters (`Approval.InvalidEvidenceNote`).
  - **Approval requests.** Every request from `work.requests` is listed with its status, recipient, sent, opened and end times; Sent/Opened ones can be cancelled. "Send again" shows only when the request has `canResend`, the person has `canSendForApproval`, the request is for the estimate that can be answered now (the server refuses to resend a superseded version), that estimate still matches the job, and the link can be emailed. An open request only hides "Send for approval" when it is for that same estimate: an open request for an older version is replaced when the newer one is sent, so a mechanic who cannot cancel it is never stuck. When the link cannot be emailed the reason is shown (no email, or a phone number the approval page cannot check against).
  - **Form limits and resets.** Use notes are capped at 300 characters and a correction needs a 3–300 character reason (`WorkEntry.ReasonMinLength/MaxLength`); a completion that differs from the approved amount needs a 3–500 character reason (`CompletionBuilder.DifferenceReason*`). A use entry's `entryId` is tied to its inputs, so a retry after a failure reuses it only while quantity, kind and reason are unchanged. Opening another job closes the line form and the use box. Lines named by a refused completion are kept only when the answer is for the job still shown. The favourite picker in the line form shows "no favourite" once an edit unlinks it.
  - **Lines.** A declined line shows its description struck through, an inline "Do not do this work" warning, and the customer's note and comment. Each use entry shows its time and whether it was recorded on declined work. In the line form, why-needed and impact are each empty or 10–500 characters, with inline errors, and the hint gives a plain-language example and warns against internal codes. A favourite picked in the form stays linked only while type, description, unit and price still match it.
- **Alerts**: `AlertsBellComponent` in the shell header asks `GET /api/alerts` once a minute while the app is visible and someone is signed in, and again when it becomes visible; opening an alert marks it read and opens the job (not if the workshop changed meanwhile). The list closes on Escape (focus returns to the bell) or a tap outside it. Switching workshop empties the bell at once and asks the new workshop (a late answer for the old one is dropped); signing out empties it and stops asking.
- **Owner settings**: `WorkSettingsComponent` on the Staff screen edits the approval link lifetime (1–14 days), hiding prices from mechanics, and the favourite parts and labour list. A favourite's why-needed and impact are each empty or 10–500 characters, as for a job line (`Line.InvalidReason`). It loads again from scratch when the active workshop changes, clearing the old values at once; every load, save and removal belongs to the workshop it started in, and its answer, error and busy state are dropped once the workshop changes (a removal confirmed after a switch is not sent).
- **Job history**: `JobEventKind` and `jobs.history.*` cover every server event kind, Stage 5 included (lines, estimates, approval requests and answers, use, completion, delivery, customer changes); `job-field-format.ts` labels and formats the Stage 5 field names (line fields, price in rupees, approval answer and method, completion fields, customer fields).

