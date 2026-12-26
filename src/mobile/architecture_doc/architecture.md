# Sankrav Garage Android client architecture

## Ownership and foldable posture

Android owns a native Kotlin and Jetpack Compose application under `src/mobile/android/` talking to the Sankrav Garage
API. Shared inputs are domain contracts (`src/contracts/`), web design tokens, typography, brand icons, and the 9
Indian language translations. Workshop authorization, job state transitions, estimate approval rules, and billing
boundaries remain server-owned.

One lifecycle-aware `ViewModel` (`GarageModel`) owns the active task above the adaptive view. A width, orientation,
foldable hinge, keyboard, or font-scale change may add or remove the companion pane without recreating the model or
losing in-progress state:

- **Foldable awareness**: `currentFold()` reads `currentWindowAdaptiveInfoV2().windowPosture` and separates panes around
  occluding, separating, or half-opened hinges (`arrange()` and `workspacePanels()` in `theme/AdaptiveLayout.kt`).
- **Book mode (vertical hinge)**: splits companion and primary panes across the hinge with hinge clearance (`Scale.sm`).
- **Tabletop mode (horizontal hinge)**: separates top and bottom panes around the horizontal crease, collapsing
  multi-pane workspace lists to the primary pane when needed.
- **Compact & accessibility fallback**: narrows cleanly to a single pane when a fold region is below `Scale.compact`
  (320 dp), height is below `Scale.short` (420 dp), or `fontScale > 1.65f`.
- **No accidental side effects**: layout changes, folding/unfolding, locale switches, and backgrounding must never
  submit a form or mint a new idempotency key. Views render state and dispatch events; services own I/O, storage, and
  retry decisions.

## Root, session and features

- **One application.** The Garage API is the only client of Sankrav Account. It owns the private receivers
  and five service credentials for code exchange, invitations, status, signals and event delivery. Android
  communicates with the Garage API and opens the system browser. Sankrav Account owns verification and recovery.
- **One activity, one router.** `MainActivity` uses `singleTask` so verified links arrive at the original task.
  `AuthRepository` generates a 32-byte random verifier. Its base64url representation stays encrypted beside the
  pending Garage attempt and installation ID. Only the SHA-256 challenge goes to `identity/app/start`.
  The Custom Tab URL must exactly match the configured Garage HTTPS origin, app sign-in path and expected attempt.
  A cold or warm `/app-return/android` link must have a raw 43-character code fragment. The app removes the
  stored attempt under a mutex before one `identity/app/complete` call. Duplicate, expired and unsolicited links
  cannot create a session. A browser close cancels the pending attempt. The account portal opens in the browser. When the saved portal origin is absent, tapping the link
  requests the Garage bootstrap endpoint. Receiving an unsolicited app link cannot trigger this request.
- **Session continuity.** On a temporary service failure, the app keeps the current refresh token and drafts,
  respects Retry-After and probes session health without replaying a write.
- **Guided Owner verification.** The session's `ownerVerified` flag reports second-factor evidence. Workshop
  permissions still come from membership. Creating a workshop or choosing an Owner membership without that
  evidence starts an app attempt with `requireMfa`. Fresh login remains independent.
  An ordinary sign-in that returns `second-factor-needed` and the staff ID can start one guided attempt.
  Android never collects authenticator or recovery codes.
- **Return and cancellation.** An encrypted setup draft retains the exact request key, person, installation and
  details for up to fifteen minutes. Only a live single-use pending attempt can authorize automatic submission.
  A verified reply must match the same person and installation, and a switch must still match the selected Owner
  membership. The new session publishes the intended action once for the workshop model. Cancellation or failure
  keeps details editable and leaves an existing workspace in place. Ambiguous writes still use explicit recovery.
- **Central sign-out.** Local sign-out clears credentials and push bindings before network cleanup. Only an
  encrypted revocation capability survives offline. WorkManager retries its delivery over a connected network.
  Before another sign-in the app tries to flush queued
  revocations and forces fresh authentication even when the server has accepted the sign-out for processing.
- **State owners.** `GarageModel` renders `SessionState` (restoring, signed out, setup, selection, active, locked)
  and owns the destination, the intake task, the switcher, sign-out counts and lock retry. Each flow has one model in
  the activity's `ViewModelStore`, including `PhotosModel`, `NotesModel` and `WorkModel`. Typed text is
  snapshot state in the model. The verifier and return code never reach saved state.
- **Epoch resets.** Whenever the workspace epoch changes (sign-in, switch, role change, sign-out) the root calls
  `reset()` on every feature model through `ShellHooks`, so no result from the previous workspace can repaint the new
  one. Sign-out locks the session and advances the epoch before resetting features, cleaning up and revoking credentials.
- **Intake flow.** The root supplies a local camera and gallery pane to the intake task. Details advance to
  optional photos and then the required rough estimate. Only Open job submits. Confirmation opens Documents.
  After the journal commits the new job ID on staged photos, the submitter wakes the outbox even in the background.
  The first receipt waits for active uploads and preserves the chosen language and photo order. Failed or blocked
  photos remain in Photos for review. Once documents and uploads settle after a confirmed intake (and while staff stay
  on Documents), Android automatically freezes the first intake receipt and creates the customer link once per job,
  matching the web flow: it sends the link and access code by WhatsApp when no email is set and WhatsApp is enabled,
  never opens the Android Sharesheet automatically, and opens the link form cleanly when email is required or changed
  meanwhile. Manual share records the saved version before requesting the link and uses a one-shot chooser flag when
  WhatsApp did not deliver the link.
- **Layout.** Pre-shell screens use `resolveLayout(navigation = false)` with the brand companion beside sign-in; the
  shell resolves the area below its top bar with navigation and hands destinations the layout in their own coordinates.
  The keyboard pads panes, never the whole window, so it cannot collapse a two-pane layout.

## Job detail and offline evidence

The pinned identity is a sibling of the clipped scrolling region. The summary, actions and tab contents scroll
beneath it. Work complete disables all job edits. The active job filter still includes it. Owner and Manager
reopening requires the server to allow In progress. The returned revision restores normal role permissions. After delivery or cancellation,
authorized users may view existing photos and add notes. New uploads and removal stay disabled. The outbox
checks for an existing ID before asking the server to confirm a matching replay on a completed, delivered or cancelled job.

The activity registers the system picker independently of the Photos tab. The saved ticket contains a random
request identifier, membership fingerprint, role, target job and category or guide step. Result URIs stay in
memory. Restoration checks the returning member and role, then reads the job again before applying the result.
A locked, inaccessible or different job cannot consume it. Selecting the restored job keeps the claimed result
until that job's Photos task applies it. Sign-out, a closed or revoked job, or binding another job drops it at once.

The Intake tab ends with the customer's WhatsApp messages (`JobMessages`, `JobMessagesSection`) for desk roles, unless
messaging is off. The button names the number the server will use and sends only a message ID, a kind and the
`recipientKey` that stands for that number. The ID is kept after a lost reply, so pressing again never sends twice. A
read started before a message was saved is dropped. The newest status is a polite live region. The queue for offline work does not hold messages.

The new and edit customer sheets have a switch for whether the customer agrees to WhatsApp messages. It starts on, also
for a customer who was never asked, and is sent only when the sheet is saved. Saving an edit from a job reloads its messages.

`JobFeatures` supplies Photos, Work and Notes to `JobsRoute`. Changing or closing a job clears the feature
models. Outbox events carry the workspace epoch and job ID. A revoked job leaves the list and detail immediately,
and a successful send refreshes the matching open job. Only the selected supplied tab activates its content.

Room version 4 preserves the typed estimate on the draft. Intake photos use a local target containing the
request key and vehicle ID. The worker and its scheduler exclude those targets. The same Room transaction that
retires the confirmed journal entry moves the photos to the real job ID. An unresolved journal entry protects
its files across sign-out. A discarded draft loses its photos during cleanup or the next startup sweep.

Room version 2 adds `outbox_items`. Version 3 separates automatic retry timing from server Retry-After deadlines.
The migration preserves existing combined deadlines because version 2 did not record their source. New local
network delays allow immediate manual retry. Rows belong to the account, workshop and membership together.
Notes, Photos and the workshop-wide queue share one action rule: an item never tried yet offers neither Retry nor
Discard. Queue Retry follows the item's own job, not the job on screen. The last lock seen for that job decides,
and an item that failed with `Job.Closed` stays locked until its job is seen open again.

A note enters WAITING after trimming. At shutter or picker return the app starts one bounded location lookup
for that capture. A gallery image needs a recent, trustworthy capture time to use device coordinates. Embedded
coordinates take precedence. Choosing a category does not restart the lookup. A PREPARING reservation owns
the staged input while `PhotoProcessor` serializes decoding and JPEG encoding. Both final files must be in place
before a single conditional update makes the photo eligible. Invalid input, oversize output and cancelled
captures release their reservations. Sign-out locks the session before cancelling capture. A failed output write
is a storage failure, not unreadable input: recovery keeps the staged input PREPARING and the next foreground
wake encodes it again. Blocking a revoked job leaves PREPARING rows to their writer, so a cancelled capture never
leaves a blocked row without input.

One process startup sweep runs before session restore. It reclaims all prior process claims and removes orphan
files. Activation recovers usable staged input for that member only. Missing input requires recapture. Within
a live process, cancellation releases only the specific claim IDs still owned by that batch.

`OutboxScheduler` maintains connected WorkManager jobs for draining and delayed wake-up. Room determines which
rows are due. After process death a due row can replace a delayed idle drain. A server cooldown still applies.
No request ever replaces a name with a RUNNING worker; it follows the run instead. Lock contention
(`409 Concurrency.Conflict`) retries with the normal backoff.
A sender verifies access before sending and checks ownership of the claim before retiring it. A 401 can repeat
one keyed evidence send after refresh, including fresh authorization, claim and reconciliation checks.
The local ID stays fixed through throttling, lost replies and restarts. A matching note ID must also match its
author and body. The queue never switches workshops. Sign-out counts exclude other users and include all workshops
of the outgoing user. Pending evidence remains private to the original membership.

## Online work changes

`WorkModel` owns form input, review state and pending requests. `WorkRules` combines role ceilings with the current
work projection. The server provides approval coverage, totals, completion freshness and request permissions.
When a newer detail arrives during a request, queue a follow-up Work read unless the response already
covers the revision. Resume preserves command feedback. Explicit refresh clears it.
On a revision conflict, the returned job detail updates the job book. Work reloads separately before staff can
review and reapply edits. Only edited fields are reapplied to a line.

Confirmed writes supply the current Work projection. Temporary rate-limit rejections retain the input and
disable submission until the deadline. A timer can trigger a read to resolve stale data, never a write.
An unreadable frozen request is shown for manual removal with replay disabled.

`core/favourites` supplies the workshop editor, its state and the shared line fields. The editor binds to a
workspace without a job ID. The line picker loads on demand, and a failed favourites read leaves the Work
projection usable. Staff can reuse the editor without importing a Work feature. The job header applies
the desk role and the latest customer-edit permission. Contact changes preserve the historical intake snapshot.

Estimate, completion and usage requests use the encrypted operation journal. Associated data binds their
operation type and target as well as the original scope and ID. Intake records retain the Stage 1 encoding.
Explicit retries reuse the exact JSON, including the original language and revision. Unkeyed actions such as
delivery reload after an uncertain response. The evidence worker has no path to these commands.

## Documents, alerts and push

`core/documents` owns the document DTOs, the link and filename rules, the private PDF store and the print and share
helpers. `features/documents` holds `DocumentsModel` for receipts and PDFs and `DocumentLinks` for customer links.
A receipt is frozen when staff tap Save: the request key, revision, language and photo order go into the encrypted
operation journal before the first send. A lost reply leaves a pending receipt that only an explicit retry resends,
with the same body. A 503 rate limit on the first attempt proves nothing was committed, so that record is dropped.
`GarageApi.stream` downloads a PDF only as `application/pdf` into `cacheDir/pdfs/<documentId>/` through a temporary
file. `PdfStore` grants read access to the chosen viewer or print service through the FileProvider, revokes grants
when the screen resumes, and deletes every copy at startup, on a workspace change and at sign-out. A pending PDF is
rechecked six times, ten seconds apart, and is never created again from the phone.

Only the creation reply carries a link URL. It stays in the open sheet's memory and is never logged or stored.
An uncertain creation is never retried: the model reloads the version list and asks staff to check it. The share
chooser reports a chosen target through an `IntentSender` and a per-link random token, so a dismissed chooser
records nothing. Share and copy are each recorded at most once per link. Resend and revoke re-read the link first
and act only while it is live.

`AlertsModel` reads `/alerts` on activation, foreground, opening Alerts, pull, push hints, dropped pushes and taps.
Overlapping refreshes merge into one follow-up read. Without working push it polls every minute in the foreground
only. A server `Retry-After` holds reads and mark-all-read until it passes; its timer is cancelled with the
workspace. Opening an alert marks it read optimistically, lowering the server's unread count by one, and the next
read corrects it. `StaffModel` binds only for an Owner. A 403 refreshes
the workspace through `selectWorkshop`, so Owner-only controls disappear after a role change. The ageing save sends
the whole profile with only `jobAgeingDays` changed.

`core/notifications` keeps push optional. Firebase options come from Gradle properties, `FirebaseInitProvider` is
removed, and auto-init, analytics collection and the Google Services plugin are off. Without configuration
`NoPushTokens` reports push as unavailable and nothing calls Firebase. `PushRegistration` is a session participant:

- One random binding ID per workspace, keyed by a SHA-256 of the user, workshop, membership and role, survives process
  death so a push that starts the app can still be matched. Leaving a workspace (switch, role change, expiry,
  sign-out or a new sign-in) forgets it, so the next activation always registers a fresh binding. A routine token
  rotation keeps the workspace and the binding; the server keeps it deliverable through the session family.
- Registration runs for each active workspace once notifications are allowed. Every foreground rechecks notification
  access: turning it off in system settings stops relying on push (Alerts polls), and turning it on registers. A
  token callback re-registers only when the server has not accepted that token for this workspace, so the token that
  registration itself reports back is not sent twice. A token callback can start the process; it starts the services
  and waits up to 18 s (data pushes keep 8 s) for the remembered session and the registration; if that runs out, the
  next foreground start registers the token. An unregistered token is cleared only if it is still the
  current one. `onDeletedMessages` asks the foreground for an alert refresh. When Android will no longer show the
  permission dialog, the banner's Turn on opens the app's notification settings.
- A data push must have exactly `type`, `bindingId` and `alertId`. The service waits for the session to settle,
  checks the binding and owner, reads the alert list and shows a generic notification only for an unread alert the
  person can still see. Notifications use the alert ID as their key, so a duplicate hint replaces the earlier one.
- A tap carries only the two IDs in an immutable `PendingIntent`. `AlertTaps` (a ViewModel over saved state) keeps
  it across rotation, fold changes and process death until the shell takes it once; a relaunch from Recents is not a
  tap. The shell acts only after the binding matches and a fresh, successful read still lists the alert; a failed or
  cooling-down read shows Alerts instead. If another open job has an unsaved intake edit, Work editor or note text,
  the alert stays unread on Alerts with a notice rather than discarding it. A job opened before Jobs first binds (a
  cold start) keeps the Work tab.
- Sign-out clears the stored binding and the cached token and cancels alert notifications before Sign In shows.
  Unregistering the FCM token (only if Firebase was started, bounded to ten seconds) and deleting the outgoing
  binding on the server with the outgoing bearer run afterwards in the background. Only the binding of the workspace
  that ended is deleted, never one a newer session registered. Forgotten bindings are kept per account and only that
  account's revocation deletes them. A binding forgotten on a workspace switch therefore stays listed until that
  account's next sign-out, which sends one extra DELETE the server ignores; this is accepted. The next registration waits for the pending unregistration first. A
  registration whose workspace ended while it was in flight commits nothing. A session that ends as Signed out without
  a workspace to leave (a failed restore) also drops the stored binding and its notifications. A tap or push must match
  both the stored binding and the active workspace's owner. A workspace change in the middle of a registration or a
  push read ends that call without effect.
- Push hints refresh Alerts only while the app is started. During a server cooldown the Alerts screen shows the
  countdown and disables refresh, retry and mark-all-read, and opening an alert does not mark it read. Only the latest
  notification tap routes.

## Security

- **Screen privacy**: `MainActivity` sets `WindowManager.LayoutParams.FLAG_SECURE` to prevent screenshots and recents
  previews of customer/vehicle data. Only an opted-in local `developmentDebug` build
  (`-Pdevelopment.allowScreenshots=true`) skips it; every other variant compiles `ALLOW_SCREENSHOTS = false`.
- **Encrypted local storage**: `AndroidSecretStore` encrypts durable installation secrets with an `AndroidKeyStore`
  AES-256-GCM key bound by key-name AAD, written atomically with `AtomicFile` and `fd.sync()` inside `noBackupFilesDir`.
- **No backups or device transfer**: `AndroidManifest.xml` disables `android:allowBackup` and `data_extraction_rules.xml`
  excludes `root`, `database`, `sharedpref`, and `file` from both cloud backup and device transfer.
- **Encrypted transport**: `usesCleartextTraffic="false"` and `network_security_config.xml` prohibit cleartext in all
  staging and production builds. Only the `development` flavor allows cleartext to loopback (`10.0.2.2`, `127.0.0.1`).
- **Private documents and push**: PDFs live only in `cacheDir/pdfs` behind a non-exported FileProvider. Link URLs stay
  in memory. Push payloads hold only random IDs, and lock-screen notifications never name a customer, vehicle or job.
- **One-shot API commands**: `GarageApi` disables OkHttp connection retries and redirect following, validates every
  request path as a strict relative path, and maps server errors through safe problem codes (`ApiFailure`) without
  exposing raw exception text or logging credentials.

## Recovery after sign-out

- Workshop setup persists the original JSON and UUID in the encrypted secret store before sending. Each account has
  its own record because setup precedes membership. An empty membership check leaves the key in place. Staff can
  review the frozen details and retry explicitly. The API returns 201 for creation or 200 for replay. Both require a
  fresh session for the same account and workshop. A conflict prompts a membership check before a fresh setup.
- An unconfirmed intake keeps its plate, make and model, customer and phone inside the encrypted journal payload.
  The display summary is local to that membership. Only the original request body goes to the API. Older records
  without a summary still replay unchanged and show an earlier-job label if the editable draft is gone.
- Sign-out removes editable drafts and keeps unresolved commands. The confirmation counts a draft with a matching
  journal record only once, as an unconfirmed job.

## Code generation and maintainability guardrails

All handwritten Kotlin sources (`app/src/{main,test,androidTest}` and `benchmark/src`) are checked by:

1. **Kotlin PSI** (`scripts/quality/mobile/android/InspectKotlin.java`): enforces limits from `scripts/quality/scope.mjs`
   (500 lines/file, 80 lines/function, 6 params, 4 nesting levels, 140-char lines) plus architectural rules (`view-io`,
   `feature-import`, `unsafe-log`, `literal-theme`, `unlocalized`, `invalid-suppression`).
2. **ktlint & detekt**: official Kotlin formatting and complexity/bug rules with `maxIssues: 0` and warnings as errors.
3. **Android Lint & Kotlin compiler**: `allWarningsAsErrors = true`, `warningsAsErrors = true`, `abortOnError = true`.
   The three checks for newer versions are informational (`app/lint.xml`), because their result depends on the day.
4. **Gradle lockfiles, license check, and release verification**: `lockAllConfigurations()`, `licences.py`, and
   `reports.py` verifying R8 optimization, manifest flags, privacy XML, and `profgen` baseline profiles.
