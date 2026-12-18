# Sankrav Garage Android Application — Detailed Specification

This is the target product and implementation contract for the standalone Sankrav Garage Android app. The Garage API owns workshop access and business rules. Sankrav Retail Android supplies reference patterns for lifecycle, secure storage, networking and camera handling.

**Document maintenance.** Keep the repository specification at `src/mobile/SPEC.md` and the Desktop working copy synchronized. Compare both before editing, reconcile independent changes and verify identical content after updates.

**Baseline reviewed 17 December 2026.** The local Garage Android scaffold includes appearance and preferences, adaptive layout, screen protection, encrypted secret storage, money helpers and a basic JSON client. The business screens, session coordinator, offline queue, capture, sharing and push integrations below are planned work. The device registration API in §4.5 is a proposed backend addition. All stages in §9 require verification.

---

## 1. Scope, Goals & Locked Decisions

### 1.1 Product Scope
- **Target**: Standalone native Android client for workshop staff (**Owner, Manager, Adviser, Mechanic**) talking to the Sankrav Garage .NET API.
- **Platform**: Android only (no iOS in this scope). `minSdk = 33` (Android 13), `targetSdk = 37`, JDK 21, Kotlin + Jetpack Compose + Material 3.
- **Form Factors**:
  - Compact phones (`360×800 dp` primary shop-floor posture, one-handed thumb ergonomics).
  - Unfolded foldables and tablets (`≥ 840 dp` expanded two-pane layouts).
  - Foldable hinges in **Book Mode** (vertical hinge) and **Tabletop Mode** (horizontal hinge) via Jetpack WindowManager (`currentWindowAdaptiveInfoV2().windowPosture`).
  - Large accessibility font scales (up to `2.0x`) and multi-window split screen.
- **Localization**: All 9 shipped Indian languages (`en-IN`, `bn-IN`, `gu-IN`, `hi-IN`, `kn-IN`, `ml-IN`, `mr-IN`, `ta-IN`, `te-IN`) via Android per-app `LocaleManager` and compiled `strings.xml` generated from the web i18n source + native strings.

### 1.2 Locked Technical Decisions
| Decision | Locked Choice | Notes |
|---|---|---|
| **Guided Intake Camera** | **CameraX** (`androidx.camera:camera-compose`, `camera-camera2`, `camera-lifecycle`) | Free, open-source Jetpack library (Apache 2.0 + `libyuv` BSD-3-Clause notice bundled in `assets/camera-licenses.txt`). Powers rapid 6-step in-app intake capture, tabletop posture, and private storage capture without leaving the app. |
| **Gallery Picker** | **Android Photo Picker** (`ActivityResultContracts.PickMultipleVisualMedia`) | System-managed multi-photo picker; requires zero broad `READ_MEDIA_IMAGES` storage permission. |
| **Push Notifications** | **Firebase Cloud Messaging (FCM)** + Android `NotificationManager` channels | Best-effort hints for recipient-specific `StaffAlert` events. The API remains authoritative. Requires backend device-token registration endpoints + privacy-safe data-only push payloads. Builds without the per-flavour Firebase Gradle properties degrade cleanly without breaking builds (no `google-services.json`, no Google Services plugin). |
| **Local Database & Outbox** | **Room (SQLite)** + private app files (`filesDir/outbox/`) | Replaces web IndexedDB & `localStorage`. Stores outbox queue metadata, pending notes, and intake drafts in Room; stores compressed JPEG bytes as private files on disk. |
| **Background Sync** | **WorkManager** | Schedule durable, conditional retries. Uploads require a usable session, current access and connectivity. Execution time and delivery are not guaranteed. |
| **Native Image Processing** | **`ExifInterface` + `ImageDecoder` / `BitmapFactory` + `Bitmap.compress(JPEG)` + `MessageDigest("SHA-256")`** | Replaces Web Worker + `OffscreenCanvas` + JS EXIF stripper + `crypto.subtle`. |
| **Secure Token Storage** | **`AndroidSecretStore` (Android Keystore AES-256-GCM in `noBackupFilesDir`)** | Already implemented in `core/storage/AndroidSecretStore.kt`. |
| **Networking** | **OkHttp 5 + Retrofit 3 + `kotlinx.serialization`** | Direct HTTPS to Garage API (`GarageApi`), one-shot commands, no retries on connection failure, no redirects, no HTTP disk cache for `/api` responses. |
| **Image Loading** | **Coil (Compose)** with memory-only / short-lived signed URL policy | Loads short-lived Azure Blob SAS `previewUrl` / `viewUrl` images without caching sensitive customer vehicle photos on shared disk. |

### 1.3 Explicit Non-Goals
- **Public Customer Pages (`/d/{token}` and `/a/{token}`)**: Remain server-rendered web pages opened by customers in their own browsers. Staff never open customer approval links inside the Android app.
- **Offline Job Creation / Offline Estimate Approval**: Only intake drafts, photos and job notes support offline entry. Online commands may retain private recovery records for reconciliation (§7.2), with no background submission. Job opening, status moves, estimates, approvals, documents, and handover require live API confirmation.
- **Client-Side Authorization**: Workshop roles, allowed job status transitions, price visibility, and approval rules remain strictly server-owned.

---

## 2. Design Direction & Foldable UX Contract

Use native Material 3 controls and keep frequent workshop actions easy to reach.

### 2.1 Visual & Interaction Principles
1. **Open Directly Into Work**: Once signed in, the app opens immediately to the live **Job Book** — zero marketing hero banners, zero welcome carousels, zero fake KPI strips.
2. **Design System Continuity**: Uses the 5 web-synced palettes (`ib-default`, `indigo-ink`, `cobalt`, `graphite`, `lagoon`) in Light and Dark modes generated into `theme/WebTokens.kt` with automated WCAG 2.2 AA (`≥ 4.5:1`) contrast verification.
3. **Typography Discipline**: Two bundled variable fonts only — **Plus Jakarta Sans** (display/titles) and **IBM Plex Sans** (body/labels). Monetary amounts, quantities, job numbers, and odometer values use `fontFeatureSettings = "tnum"` (tabular numerals) rather than a 3rd monospace font. Sentence case for all UI labels (no tracked `ALL CAPS` micro-kickers).
   - Define all visual values in `theme/GarageTheme.kt` and `theme/DesignSystem.kt`. Expose semantic status and banner colours, tabular number text styles, divider stroke, fuel gauge steps and gaps, hinge clearance and pane bounds through theme tokens. Measurements here are design targets. Feature code must consume those tokens without literal dp, sp, Color or FontWeight expressions.
4. **Native Android Controls Only**:
   - Bottom `NavigationBar` on phones; `NavigationRail` when the resolved two-pane layout fits.
   - `PrimaryScrollableTabRow` + swipeable `HorizontalPager` for Job Detail sections.
   - `ModalBottomSheet` for pickers, add/edit line forms, record-used forms, recording phone, in-person or message approvals, share link setup, and conflict resolution.
   - `Snackbar` for transient confirmations (`Saved`, `Link copied`, `Note queued`); `AlertDialog` only for genuinely destructive or interrupting confirmations (Cancel Job, Remove Member, Sign Out with pending uploads, Record on Declined Work, Revoke Link).
   - System **Predictive Back** via `BackHandler`; no hand-built `"← Back to job book"` text links.
   - **Haptic feedback** (`LocalHapticFeedback`) on fuel-gauge steps, camera shutter, and destructive confirmations.
   - **Zero clutter**: no hamburger drawers, no nested bordered cards inside cards (use spacing, 1 dp dividers from the theme, or tonal surface shifts), no decorative chips/badges above headings.

### 2.2 Foldable & Adaptive Posture Rules
- Keep the active job, draft, selection, cursor, open sheets, capture step and operation IDs in one lifecycle-aware state owner per flow above the adaptive layout. Folding, rotation, keyboard changes, resizing and locale changes must never submit a command, restart capture or issue a new operation ID. After process death restore only durable authorized state. Never save passwords, OTPs or invitation tokens in saved UI state.
- **Resolve physical folds first.** Exclude the hinge and 8 dp on each side. If either region is below 320 dp along the split axis, height is below 420 dp, font scale exceeds 1.65× or controls do not fit, use one scrollable usable region clear of the hinge. Keep the focused input above the IME.
- **Book mode** uses the two available regions for list and detail. **Tabletop mode** puts camera preview or the image above the hinge and controls below. Forms and lists use the focused region when space is tight.
- **Flat windows** use a single pane with bottom navigation below 840 dp or on accessibility fallback. Otherwise reserve rail width first, then allocate 360–420 dp to the Job Book and at least 320 dp to detail. Collapse to one pane if these cannot fit. Staff categories and editor use the same space check.
- Extend `AdaptiveLayout.kt` for this policy. Its current flat companion cap is 264 dp and its fold path bypasses the font and height checks. Navigation and screen-specific layouts must use the resolved pane configuration.

---

## 3. Roles, Permissions & Shared-Phone Security Model

### 3.1 Workshop Roles & Capability Matrix
All permissions are enforced by the server and mirrored in UI visibility via `activeWorkshop.role`, `JobDetailDto.allowedStatuses`, and `JobWorkDto.permissions`:

| Capability | Owner | Manager | Adviser | Mechanic |
|---|:---:|:---:|:---:|:---:|
| View Job Book & Job Details | Yes | Yes | Yes | Assigned jobs only |
| See job ageing warnings | Yes | Yes | No | No |
| Open New Job / Edit Intake / Manage Customers & Vehicles | Yes | Yes | Yes | No |
| Assign Mechanic / Remove Photos | Yes | Yes | Yes | No |
| Move Status / Set Delay Reason | Per `allowedStatuses` | Per `allowedStatuses` | Per `allowedStatuses` | Per `allowedStatuses` |
| Take/Upload Photos & Add Notes | Yes | Yes | Yes | Yes |
| Add/Edit/Remove Work Lines & Record Used | Yes | Yes | Yes | Yes |
| View/Set Prices | Yes | Yes | Yes | Only if `!hidePricesFromMechanics` (`permissions.canSeePrices`/`canSetPrices`) |
| Create Estimate & Email Approval Link | Yes | Yes | Yes | Only if `permissions.canSendForApproval` |
| Record Phone, In-Person or Message Approval | Yes | Yes | Yes | No (`permissions.canRecordApproval`) |
| Complete & Deliver Job | Yes | Yes | Yes | No (`permissions.canCompleteAndDeliver`) |
| Create/Share/Revoke Documents & Download PDF | Yes | Yes | Yes | View list only |
| Manage Staff, Invitations, Ageing, Document & Work Settings | Yes | No | No | No |
| Manage Favourite Parts & Labour | Yes | Yes | Yes | No |

These are role ceilings. Apply `canEditLines`, `canSeePrices`, `canSetPrices`, `canSendForApproval`, `canRecordApproval`, `canCompleteAndDeliver` and `canEditCustomer` from the latest work response. Disable line changes, new approvals and handover on closed jobs. Honour redaction in favourites, documents and history. Delivery is a dedicated command, never a status move. Mechanics see only assigned jobs across lists, searches and deep links. On lost access or `Job.NotFound`, clear stale detail, signed images and related UI, block affected local items and refresh the list.

**Closed jobs.** Delivered and Cancelled jobs still accept notes from authorized members. Keep photos viewable, but block new uploads and removal for every role. An exact replay of a photo already saved may reconcile a lost response. A queued photo that was never saved stays local with an error and may be discarded. Loss of visibility still blocks access.

### 3.2 Shared-Phone Security Invariants
Workshops frequently share a single Android phone across shifts:
1. **Screen Privacy**: `MainActivity` applies `WindowManager.LayoutParams.FLAG_SECURE` so customer phone numbers, plates, estimates, and photos never appear in Android Recents thumbnails or screenshots.
2. **Access vs. Refresh Credentials**:
   - **Access token**: Held strictly in process memory (`SessionManager`). Never written to disk.
   - **Refresh token (one-use rotating)**:
     - If **"Keep me signed in"** is unchecked: held in memory only; process death requires sign-in.
     - If **"Keep me signed in"** is checked: encrypted via `AndroidSecretStore` (Android Keystore AES-256-GCM, key `garage-secrets-v1`, AAD bound to storage key name, `AtomicFile` + `fd.sync()`, stored in `noBackupFilesDir`).
3. **Single-Use Refresh Token Rotation**:
   - Serialize foreground, worker, restore and switch exchanges with one coordinator. Inside the mutex recheck account, workshop, epoch and token generation. Reuse a completed refresh for concurrent callers in the same scope. Never let an old request authorize work in a new scope.
   - Remembered sessions atomically replace the old durable refresh token with a pending marker before sending. Commit the validated successor to secure storage before publishing access. For memory-only sessions perform both steps in memory, with no credential or rotation marker on disk.
   - Validate user, expiries, replacement token, returned session ID, active workshop, membership and current role. Garage issues a successor session row on rotation. Adopt its new ID. A routine rotation keeps the push binding, which the server ties to the session family; a rotation that changes workshop, membership or role ends the workspace and registers a fresh binding. A lost reply, unresolved marker or invalid successor requires local credential cleanup and sign-in. Reusing a consumed token can revoke the entire family.
   - Retry an authorized read once after refresh. Never automatically replay ordinary writes. Only reconcile keyed operations under §7.2. Authentication failures on sign-in and refresh must never trigger recursive refresh.
4. **Shared-phone sign-out**
   - Count preparing, waiting, uploading, failed and blocked items across all workshops of the outgoing account. Show counts and warn that editable drafts will be discarded. Exclude frozen submissions from the draft count and explain that unconfirmed jobs stay on this phone for the same member. Explain that eligible items resume only after the same member returns to the relevant workshop and blocked items require review.
   - On confirmation immediately lock the old workspace, increment its epoch, stop new work, cancel capture and uploads, dismiss notifications and clear UI, access, images and PDF grants. Ignore late callbacks. Keep only a short-lived in-memory copy of the outgoing revocation credentials for cleanup.
   - Serialize credential removal with rotation. Off the UI thread durably invalidate remembered access, clear editable drafts across all workshops, purge caches and discard incomplete temporary captures. Preserve isolated queued items and unresolved operation records. A new login must wait for local cleanup. On failure show `logoutIncomplete` and retry cleanup before unlocking. Resume interrupted cleanup at startup.
   - Show Sign In without waiting for the network. Attempt scoped push deletion with the outgoing bearer, then `POST /api/auth/sign-out` with the outgoing refresh token or authenticated session. Always attempt revocation even if push deletion fails. Clear revocation credentials afterward. A credential-free 204 does not prove revocation.
5. **Workshop switching**
   - Suspend old work, advance the workspace epoch and clear prior stores, notification UI, images and PDF grants. Under the same coordinator send `POST /api/auth/refresh` with `{refreshToken, workshopId}`. Only a verified target membership can activate that workshop. Apply role changes before rendering. On denied or uncertain switch remain locked pending fresh authentication. Never switch by editing a local ID.
   - Rebind eligible notifications and wake only the new active membership’s work. Every callback must still match its original account, membership, workspace epoch and operation before changing state.
6. **Zero Backups & Strict Transport**:
   - `android:allowBackup="false"`, `data_extraction_rules.xml` excludes `root`, `database`, `sharedpref`, and `file` from both cloud backup and device transfer.
   - `usesCleartextTraffic="false"` and `network_security_config.xml` block cleartext everywhere except `development` loopback (`10.0.2.2`, `127.0.0.1`).

---

## 4. System Architecture & Native Subsystems (HLD Inputs)

### 4.1 Package Architecture
Production features cannot import one another under `InspectKotlin.java`. Compose at the root. GarageScreen supplies tab slots to the jobs shell, including Photos, Work and Documents. GarageModel routes typed events for intake, guided capture, navigation and refresh. Jobs emits a capture event without importing photos. Work and Staff both use the shared favourites editor. Keep shared sheets and contracts in core, with no imports back into features. Keep HTTP, Room and file access in services outside views.

```text
com.sankrav.garage/
├── MainActivity.kt                  # Single Activity, edge-to-edge, FLAG_SECURE, deep links
├── GarageModel.kt / GarageScreen.kt # Root shell ViewModel + adaptive/foldable host
├── core/
│   ├── api/                         # GarageApi, DTOs, PublicError mapping, multipart upload
│   ├── auth/                        # SessionManager, RefreshCoordinator (Mutex), AuthRepository
│   ├── storage/                     # SecretStore, AndroidSecretStore, PreferencesStore
│   ├── db/                          # Room Database, DAOs, Entities (Outbox, IntakeDraft)
│   ├── outbox/                      # OutboxRepository, OutboxUploadWorker (WorkManager), OutboxScheduler
│   ├── photos/                      # CameraX controller, ImageCompressor, ExifEvidenceExtractor, LocationProvider
│   ├── notifications/               # GarageMessagingService (FCM), PushTokenManager, NotificationRouter
│   ├── documents/                   # PdfPrintHelper, ShareSheetHelper (FileProvider)
│   ├── money/                       # MoneyMath (verified against tests/contracts/money-v1.json)
│   ├── favourites/                  # FavouritesEditor and shared editor state
│   ├── customers/                   # CustomerEdit and VehicleMove sheets
│   └── ui/                          # Shared Material 3 controls, PlateBadge, FuelGauge, ConflictSheet
├── theme/                           # Generated WebTokens, GarageTheme, AdaptiveLayout, DesignSystem, SettingsScreen
└── features/
    ├── auth/                        # SignIn, SignUp+Verify, PasswordReset, AcceptInvitation
    ├── workshop/                    # WorkshopSetup, WorkshopSelection
    ├── jobs/                        # JobBook, JobDetail shell, JobActions, Notes, History, ConflictDialog
    ├── intake/                      # CustomerPicker, IntakeDetails
    ├── photos/                      # GuidedCameraScreen, JobPhotosTab, PhotoViewer
    ├── work/                        # JobWorkTab, LineFormSheet, RecordUsedSheet, ApprovalsSheet, HandoverSection
    ├── documents/                   # JobDocumentsTab, ReceiptPreviewSheet, ShareLinkSheet
    ├── alerts/                      # AlertsScreen
    └── staff/                       # StaffHub, TeamMembers, WorkshopPolicies
```

### 4.2 Room Database & File Storage Schema

Database name: `sankrav_garage.db` (inside private app database dir, excluded from backup).

#### Table: `outbox_items`
| Column | Type | Purpose |
|---|---|---|
| `id` | `TEXT PK` | Client-generated UUID (`photoId` for photos, `noteId` for notes) — server idempotency key. |
| `owner_key` | `TEXT NOT NULL` | `"{userId}:{workshopId}"` — strict shared-phone isolation index. |
| `member_id` | `TEXT NOT NULL` | Original workshop membership UUID. A replacement membership cannot inherit queued items. |
| `job_id` | `TEXT NOT NULL` | Target job UUID (indexed with `owner_key`). |
| `item_type` | `TEXT NOT NULL` | `PHOTO` or `NOTE`. |
| `state` | `TEXT NOT NULL` | `PREPARING`, `WAITING`, `UPLOADING`, `FAILED`, `BLOCKED`. |
| `claim_id` / `lease_until_epoch_ms` | `TEXT / INTEGER` | Worker claim and expiry for crash recovery. Only the current claim may finalize a send. |
| `created_at_epoch_ms` | `INTEGER NOT NULL` | FIFO ordering per owner. |
| `attempt_count` | `INTEGER NOT NULL` | Retry counter for backoff calculation. |
| `next_retry_at_epoch_ms` | `INTEGER` | Earliest retry timestamp including any server cooldown. |
| `error_code` | `TEXT` | Server problem code (`Photo.LimitReached`, `Job.NoteIdTaken`, etc.) when `FAILED`. |
| `note_body` | `TEXT` | Plain text body for `NOTE` items. |
| `photo_kind` | `TEXT` | `FuelGauge`, `Outside`, `Damage`, `Other`. |
| `photo_file_path` | `TEXT` | Relative path under `filesDir/outbox/` to compressed full JPEG. |
| `preview_file_path` | `TEXT` | Relative path under `filesDir/outbox/` to 480 px JPEG thumbnail. |
| `sha256_hex` | `TEXT` | Lowercase hex SHA-256 of `photo_file_path` bytes. |
| `width` / `height` / `bytes` | `INTEGER` | Compressed photo dimensions and byte size. |
| `taken_at_iso` | `TEXT` | ISO-8601 UTC timestamp (`File` EXIF or `Device` clock). |
| `taken_at_source` | `TEXT` | `File` or `Device`. |
| `latitude` / `longitude` / `accuracy_m` | `REAL` | Nullable GPS coordinates and accuracy in meters. |
| `location_source` | `TEXT` | `File`, `Device`, or `None`. |

#### Table: `intake_drafts`
| Column | Type | Purpose |
|---|---|---|
| `owner_key` / `member_id` | `TEXT / TEXT` | Composite primary key for one draft per account, workshop and membership. Delete on confirmed job creation or sign-out. |
| `request_key` | `TEXT NOT NULL` | Client-generated UUID minted once per draft and reused on every retry of `POST /api/jobs`. |
| `customer_id` / `customer_name` / `customer_phone` | `TEXT` | Selected customer snapshot. |
| `vehicle_id` / `registration_number` / `make_model` / `last_odometer_km` | `TEXT / INTEGER` | Selected vehicle snapshot. |
| `odometer_km` / `fuel_level` | `INTEGER` | Intake readings (`fuel_level` in `0..8`). |
| `complaint` / `requested_work` / `belongings` / `existing_damage` | `TEXT` | Intake text fields. |
| `expected_handover` | `TEXT` | `yyyy-MM-dd` date string. |
| `updated_at_epoch_ms` | `INTEGER NOT NULL` | Last edit timestamp. |

**Recovery records and files**

- Keep `pending_operations` keyed by account, workshop, member and operation UUID with command type, target ID, exact submitted body, submission time and outcome state. Protect these private records at rest, exclude them from backup and never include credentials. Use only for §7.2 recovery after an online attempt.
- Reserve a `PREPARING` row before capture processing. Stage input privately, write full and preview JPEGs via temporary files and atomic rename to `filesDir/outbox/{ownerHash}/{photoId}.jpg` and `{photoId}_preview.jpg`. Include membership in the directory hash. Transition to `WAITING` in one transaction only after both files and frozen metadata are ready. Remove raw input promptly.
- After validated success or confirmed discard remove the row transactionally, then delete files. On startup recover interrupted preparation from usable private input, flag missing input for recapture, reclaim expired claims and collect unreferenced temporary and final files without touching active writers.

### 4.3 CameraX, Compression & Photo Evidence Pipeline
1. **Capture Modes**:
   - **Guided Intake Mode** (launched right after opening a job): 6 skippable prompts in fixed order:
     1. `FuelGauge` (*"Photograph the fuel gauge"*)
     2. `Outside` (*"Photograph the front"*)
     3. `Outside` (*"Photograph the right side"*)
     4. `Outside` (*"Photograph the back"*)
     5. `Outside` (*"Photograph the left side"*)
     6. `Damage` (*"Photograph any damage"*)
   - **Free Capture Mode** (from Job Photos tab): Uses currently selected category (`Outside`, `Damage`, `FuelGauge`, `Other`). Keep the camera open until Done or Back. Each shot uses the category selected at shutter time. Switching categories while a shot saves affects the next shot. With `All` selected, ask for the category after capture and remember it for the following shots. Dismissing the category sheet discards just that shot.
   - **Gallery Multi-Pick**: Opens `PickMultipleVisualMedia`; processes selected URIs sequentially.
   - Request camera permission at capture time. If denied, unavailable or interrupted, preserve the step and offer retry, gallery or skip. Request optional foreground location separately, accept approximate fixes, and stop location and camera listeners on exit. Never require background location.
2. **Evidence extraction and validation**
   - Read EXIF via `ExifInterface` **before** decoding/stripping.
   - Use valid EXIF DateTimeOriginal and offset when available (`File`). Otherwise use the device capture or gallery import instant (`Device`), explicitly labeling import time. Reject dates before 2020-01-01 UTC with actionable guidance. Freeze the UTC instant to milliseconds.
   - **Location**:
     - EXIF GPS wins (`locationSource = "File"`).
     - Otherwise, attach device GPS (`locationSource = "Device"`) **only if**:
       - Camera photo (taken just now), OR
       - Gallery photo whose EXIF timestamp is within **10 minutes** of the pick time.
     - A gallery photo without embedded GPS and with a missing or more than 10-minute-old timestamp gets `locationSource = "None"` (never stamps today's workshop GPS onto an old gallery photo).
     - While the photo/camera screen is open, keep a passive/active location listener warm; accept a fix up to **60 s** old immediately, or wait at most **10 s** for a fresh fix. If there is no embedded GPS and location permission is denied, save immediately with `locationSource = "None"`.
     - If source is None, omit coordinates and accuracy. Otherwise require both coordinates within ±90° latitude and ±180° longitude. Accuracy is optional, 0–100,000 m. Freeze server-normalized values (six decimals for coordinates and one for accuracy, ties to even).
3. **Sequential Compression Pipeline** (runs one photo at a time on `Dispatchers.IO` to cap RAM usage):
   - Decode with EXIF orientation baked into pixels (`ImageDecoder` / `BitmapFactory` with `inSampleSize`).
   - Step-down ladder targeting **≤ 1.8 MB** (hard server cap **2,097,152 bytes**):
     1. Max edge `2560 px` @ JPEG quality `82`
     2. Max edge `2560 px` @ quality `72`
     3. Max edge `2560 px` @ quality `62`
     4. Max edge `2048 px` @ quality `72`
     5. Max edge `1600 px` @ quality `72`
   - If still `> 2,097,152 bytes`, fail with `Photo.TooLarge` (do not enqueue).
   - Generate **preview JPEG**: max edge `480 px` @ quality `75`, ensuring `≤ 204,800 bytes and never exceeding the server’s 512 px limit`.
   - `Bitmap.compress(CompressFormat.JPEG, ...)` emits clean JPEG without EXIF/APP1/APP13 blocks; run a fast header assertion verifying zero `0xFFE1` (APP1) / `0xFFED` (APP13) markers before hashing (the API rejects metadata-bearing uploads with `Photo.MetadataPresent`).
   - Compute `SHA-256` hex digest of the exact compressed full-photo bytes.
   - Finalize the reserved row under §4.2. Send multipart fields `photo`, `preview`, `sha256`, `kind`, `takenAt`, `takenAtSource`, `locationSource` and, where applicable, `latitude`, `longitude`, `locationAccuracyM`. Preserve both JPEGs and all submitted fields unchanged for retry.
   - Limit: max 60 photos per job (enforced by server `Photo.LimitReached`).

### 4.4 WorkManager Offline Outbox & Upload Engine
- **Scheduling.** Use unique connected work per account, workshop and membership. Room owns due times. On enqueue, startup, sign-in, workshop activation, foreground, network restoration and worker completion, schedule the earliest eligible item. Coalesce wake-ups, drain bounded batches and check again for new rows before exiting.
- **Authorization.** Restore a remembered session through §3.2 or wait for sign-in. Match user, active workshop and original member before claiming and sending. Never switch workshops in the background. On lost assignment, forbidden access or missing job, mark affected items BLOCKED and suppress private previews. Allow retry only after fresh authorization for that same membership.
- **Concurrency.** Claim due items transactionally in creation order. Use two uploads by default, up to three on fast unmetered networks and one on metered or slow networks or after timeout. Restore concurrency after three successes. Recheck the claim and session epoch on completion. Cancellation leaves recoverable work.
- **Success.** Validate returned IDs and response type under §7, then finalize once and refresh the visible job. Merge notes and photos by ID to prevent duplicates.
- **401.** Coordinate one refresh, retain the original keyed item and resume only in the same authorized scope. If authentication fails, park the item until login.
- **Transient failures.** For I/O errors, 408, 425, 429, 5xx, `Photo.BodyIncomplete` and `Photo.StorageUnavailable`, increment attempts and persist the next eligible time. Target 10 s, 30 s, 2 min, then 10 min capped. Enforce any longer Retry-After even on manual retry. Schedule delayed work from Room. WorkManager’s own retry timing is inexact and does not implement this ladder.
- **Permanent failures.** Show an actionable FAILED state. A full job requires capacity before retry, invalid evidence requires recapture, and conflicting IDs require reconciliation. Never silently replace an ID. Offer confirmed local discard without deleting server data.

### 4.5 Firebase Cloud Messaging (FCM) & Notification Architecture

#### New Backend Endpoints Required
| Method | Route | Access Policy | Purpose |
|---|---|---|---|
| POST | `/api/devices/push-token` | Signed in, active member | Upsert `{token, platform: "Android", installationId, workshopId, bindingId}`. Validate workshop against the bearer. Derive account, member and session server-side. |
| DELETE | `/api/devices/push-token` | Signed in | Conditionally delete only the caller’s matching installation, session and binding. A delayed delete cannot remove a newer registration. |

#### Backend Push Delivery Rules

- Use **active workshop only** on shared phones. A fresh random binding ID represents the current installation login and scope. Replace old bindings atomically, serialize client registration changes and reject stale or revoked sessions. Rebind on rotation, switch or token change. Invalidate on sign-out, revocation, removal and FCM UNREGISTERED. Enforce workshop isolation and recipient checks server-side.
- Dispatch asynchronously after committing the recipient’s StaffAlert. Recheck active membership, current binding and recipient before sending. Deduplicate by recipient, alert and binding. Retry transient dispatcher failures with bounded backoff.
- Register `device_push_tokens` in `TenantPolicyManifest.cs` and migrate with enabled and forced PostgreSQL row-level security. Test read, update and deletion isolation under the restricted runtime role. Invalidate bindings on role changes and require fresh registration. At dispatch recheck current job visibility using the same rule as `JobQueries.CanSee` and the alerts query. Reassignment must suppress an old mechanic’s hint even if the alert was queued earlier.
- Use data-only hints such as `{"type":"staff_alert","bindingId":"<opaque>","alertId":"<uuid>"}`. Exclude job details, contact data, comments, prices and credentials. Never trust a push to authorize navigation.

#### Android FCM Handling
- **Build fallback.** No `google-services.json` and no Google Services plugin. Firebase options come from per-flavour Gradle properties (all four or none) compiled into `BuildConfig`; the app removes Firebase's start-up provider and calls `FirebaseApp.initializeApp()` itself only once a signed-in person has allowed notifications. Resolve the same pinned messaging dependencies in all builds (§8.2). Keep automatic token initialization off. Without configuration or usable messaging, start normally with a no-op token source and foreground alert polling.
- **Runtime Permission**: Request `POST_NOTIFICATIONS` (Android 13+) cleanly after sign-in with an in-app rationale banner (never block sign-in if declined). When Android no longer shows the dialog, open the app's notification settings instead. Recheck access on every foreground so changes made in system settings start or stop push registration and polling.
- **Notification Channels**:
  - `garage_approvals` (High importance): Customer answered estimate, flagged answer, approval link locked/expired/failed, mechanic sent approval.
  - `garage_uploads` (Low importance, silent): Optional foreground notification while WorkManager uploads large photo batches.
- **Receiving and routing**
  1. Require a valid active session and matching current binding. Ignore stale or signed-out messages. Fetch the authenticated alerts for the active membership and match the alert ID. If unavailable, defer to the next refresh without showing job details.
  2. Deduplicate and display localized generic text with private lock-screen visibility. Use an immutable PendingIntent scoped to the binding and alert. Cancel posted notifications on logout, role loss or workshop switch.
  3. On tap, verify the binding, recipient and job access again. Resolve the job ID from a successful server read, mark the alert read and open Work. A failed read shows Alerts and never opens from cached data. A stale tap never switches accounts or workshops. Keep a pending tap across recreation and process death, consume it once, ignore relaunches from Recents, and never discard unsaved edits on another open job to open it.
- **Fallback.** Without Firebase, permission, or reliable delivery, load alerts on sign-in, switch, foreground, dropped messages and explicit refresh. An inactive workshop’s alerts appear when it is selected.

### 4.6 Documents, Native PDF & Share Sheet
- **Intake Receipt Preview**: Rendered natively in Compose from `DocumentPreviewDto` with prominent *"This is not an invoice"* warning banner, workshop snapshot, intake fields, and selected photos.
- **PDF Viewing & Printing**: Downloads PDF stream from `GET /api/documents/{documentId}/pdf` (§7.1 deadlines) into private `cacheDir/pdfs/` (cleaned on startup, sign-out and workshop switch, with narrow temporary read grants revoked after use), exposes a temporary `content://` URI via `FileProvider` (`grantUriPermissions="true"`), and opens either Android **`PrintManager`** (for workshop thermal/laser printing) or system PDF viewer (`Intent.ACTION_VIEW`). Never saves unprotected copies into public `Downloads/`.
- **Customer Link Sharing**:
  1. Send `recipientEmail`, `expiresInDays`, nullable `deleteAfterDeliveryDays` and explicit `saveEmailToCustomer` (server default true) to `POST /api/documents/{documentId}/links`. Only the creation response contains the URL. Keep it in active memory only.
  2. Explain “The customer needs both the link and the code sent by email.” Show Queued, Sent or Failed separately. On an uncertain response, reload link history and reconcile before offering revoke and recreate. Never automatically create another link or resend a code.
  3. Primary CTA launches native Android Share Sheet (`Intent.ACTION_SEND`, `text/plain` with **link URL only** — never the PDF or access code), plus secondary **Copy link** action.
  4. Record an actual copy or confirmed share-target selection through `POST /api/document-links/{linkId}/shared` with `channel` equal to `copy` or `share`. Dismissing the chooser does not count. Neither this event nor email submission proves receipt.

### 4.7 Deep Links & OS Intents
- **Manifest.** Keep INTERNET and optional camera hardware with CAMERA. Declare ACCESS_COARSE_LOCATION, ACCESS_FINE_LOCATION and POST_NOTIFICATIONS. Request location only during capture and handle approximate-only grants. Register a non-exported GarageMessagingService for `com.google.firebase.MESSAGING_EVENT`.
- **PDF provider.** Declare `androidx.core.content.FileProvider` with `android:authorities="${applicationId}.fileprovider"`, `exported=false`, `grantUriPermissions=true` and FILE_PROVIDER_PATHS metadata pointing to `@xml/file_paths`. Allow only `<cache-path name="pdfs" path="pdfs/" />`. Give the selected viewer temporary read access only.
- **Single activity.** Use `launchMode="singleTop"` and handle cold intents and `onNewIntent()` through one validated, single-consumption router. Retain the existing ViewModel, defer navigation until the correct session is ready and protect unsaved edits. Keep notification intents distinct from external App Links. Test warm and cold launches, recreation and repeated taps.
- **Invitations**: `https://<garage-host>/accept-invitation?token=<token>` via Android App Links (`android:autoVerify="true"`). Falls back to pasting invitation token/link manually on the Accept Invitation screen. Restrict the manifest and pasted links to configured HTTPS hosts and the exact path. Reject malformed or duplicate tokens. Publish `/.well-known/assetlinks.json` with matching package and signing fingerprints for each supported host. Never log the token.
- **Call Customer**: Tapping customer phone opens `Intent(Intent.ACTION_DIAL, "tel:...")` (no `CALL_PHONE` permission required).
- **Open Photo Location in Maps**: Tapping GPS coordinates opens `Intent(Intent.ACTION_VIEW, "geo:lat,lng?q=lat,lng(label)")`.

---

## 5. Detailed Screen-by-Screen Specification (All 17 Screens)

### Screen 1: Sign In
- **Route / Guard**: Unauthenticated entry.
- **Controls**: Email (`KeyboardType.Email`), Password (with show/hide toggle keeping cursor & focus intact), `"Keep me signed in on this device"` switch, primary **Sign in** button, text links for **Forgot password?** and **Create owner account**, top-bar **Preferences** icon button.
- Validate email (≤254 characters) and nonempty password (≤128). Send `POST /api/auth/sign-in` with email, password and optional workshopId. Map `Auth.InvalidCredentials`, `Auth.EmailNotVerified`, `Auth.AccountInactive` and `RateLimit.Exceeded` through §7.3.
- Start sign-in with a blank email on shared phones. On `Auth.EmailNotVerified`, offer **Verify email** and take the current attempt’s email into Screen 2 step 2, including Resend code. Clear the password. Preserve a pending invitation through verification and never prefill another session’s email.
- Resume a pending invitation first. Otherwise route zero memberships to setup, a verified active membership to Job Book, and memberships without an active workshop to selection via §3.2. Only then start scoped workers and optional push registration.
- **Foldable**: Left companion pane shows brand mark + 3 workshop highlights; right pane holds form.

### Screen 2: Create Owner Account & Verify Email
- **Step 1 (Register)**: Full name (`displayName`, required, ≤160), Email (required, valid, ≤254), Phone (optional, ≤32, `KeyboardType.Phone`), **Create account** → `POST /api/auth/register`.
- **Step 2 (Verify & Set Password)**: 6-digit numeric OTP input (`KeyboardType.Number`, 6-char cap), Password (8–128 chars, visibility toggle), **Verify and continue** → `POST /api/auth/verify-email`, secondary **Resend code** → `POST /api/auth/resend-verification` (respects cooldown `Auth.CodeCooldownActive`).
- **Outcome** Install the verified session via §3.2 and follow Screen 1 routing.

### Screen 3: Reset Password
- **Step 1**: Email → `POST /api/auth/password-reset` → generic confirmation notice (*"If an account exists for that email, a reset code was sent"*).
- **Step 2**: 6-digit code + New password (8–128 chars) → `POST /api/auth/password-reset/confirm` → success Snackbar + navigate to Sign In.

### Screen 4: Accept Workshop Invitation
- **Entry**: App Link with `token` query param (or manual entry).
- **States**:
  - Signed in: shows workshop invite confirmation + **Join workshop** → `POST /api/invitations/accept`.
  - Signed out, submit `token`, `displayName` and `password` for a new account. On `Invitation.SignInRequired`, preserve the token in memory through sign-in. On email mismatch prompt for the invited account. Explain expired or invalid links and allow cancellation.
- Accept returns AuthSessionResponse directly. Install it through §3.2, refresh membership and clear the pending token on completion, cancellation or expiry. If the process dies, reopen the original invitation.

### Screen 5: Workshop Setup
- **Guard**: Authenticated user with 0 workshops.
- **Controls**: Workshop name (required), Workshop phone (required), Workshop address (required, multiline), **Create workshop** → `POST /api/workshops`, top-bar **Sign out**.
- **Outcome**: Updates `SessionManager` with returned `CreateWorkshopResponse.session` through §3.2 → Screen 7 (Job Book).

### Screen 6: App Shell & Navigation
- **Workshop selection before the shell.** When memberships exist but activeWorkshop is null, show a full-screen selection state with workshop names, roles, Sign out and Retry. Reuse this selector for later switches. Disable duplicate taps, activate via §3.2 even for a single membership, and show no workshop data until confirmed. Refresh stale memberships after authentication. Zero memberships route to Screen 5.
- **Top Bar**: Active workshop name + signed-in user name & role; workshop switcher chip/sheet (only if `workshops.size > 1`); Preferences icon; Sign out icon/action.
- **Outbox Status Strip**: Appears directly beneath top bar whenever the active membership has preparing, waiting, uploading, failed or blocked outbox items (shows counts + offline state; tapping shows authorized actions under §4.4).
- **Primary Navigation**:
  - Compact phone: Bottom `NavigationBar` (`Job book`, `Alerts` with unread badge, `Staff` for Owners only, `Settings`).
  - Expanded or folded windows use the navigation selected by §2.2.

### Screen 7: Job Book (Home)
- **API** `GET /api/jobs?status=Open,InProgress,WorkComplete&assigned=me&search=…` illustrates active jobs assigned to me. Use singular `status` with comma-separated enum names. Omit it for all visible jobs. Omit `assigned` by default and omit empty search. Encode parameter values.
- Limit search to 100 characters. The API returns up to 200 visible jobs without pagination. At the cap, prompt the user to narrow the search and avoid claiming a complete count. Distinguish no matches (clear filters), no assigned jobs (mechanic), and an empty workshop (unfiltered desk view). Hide My jobs only for mechanics. Only Owners and Managers see ageing warnings and only when the server sets isAgeing. Never infer ageing from daysOpen.
- **Top Controls**:
  - Live search bar (job #, registration plate, customer name, phone; debounced 300 ms, latest-query cancellation).
  - Filter row: Status filter chip (`Active jobs` default = `Open, InProgress, WorkComplete` / `All jobs` / individual status) + `My jobs only` filter chip (`assigned=me`).
  - Pull-to-refresh (`PullToRefreshBox`).
- **Job Row Anatomy**:
  - Formatted registration **Plate Badge** + tabular `#jobNumber` + semantic status label.
  - Customer name + vehicle make/model.
  - Metadata line: Delay tag (`Waiting for approval` / `Waiting for parts`), Ageing warning (`Open X days` if `isAgeing`), Due/Overdue date (in workshop `timeZone`), Assignee name, Opened time (in workshop `timeZone`).
  - Subtle left tonal accent bar for overdue/ageing vs. delayed jobs (no cluttered card cages).
- **Primary Action**: Extended FAB **New job** (visible only to Owner, Manager, Adviser).
- **Foldable Two-Pane**: Left pane (`360–420 dp`) renders Job Book list with selected row highlight; right pane renders Screen 10 (Job Detail) for the selected job.

### Screen 8: New Job — Pick Customer & Vehicle (Step 1 of 2)
- **Guard**: Owner / Manager / Adviser only.
- **Draft Restoration**: On open, checks `intake_drafts` in Room for the verified account, workshop and membership. If present, restores selection & intake fields with an info banner (*"Your unfinished intake was restored"*) + **Start over** action. Unresolved submissions take precedence over editable drafts. Disable Start over until reconciled.
- **Search Mode**: `GET /api/customers?search=...` showing customers who share phones separately, each listing their vehicle plates (tap any vehicle to advance to Step 2) + **Add vehicle** + **Edit customer**.
- Limit search to 100 characters and show at most 20 results. Offer refinement at the cap. Require trimmed customer name (1–160), phone (1–32 with at least one digit), optional valid email (≤254), nonempty normalized registration (formatted length ≤32) and optional make/model (≤120).
- Before customer creation, search by phone and compare the last ten digits after stripping non-digits. Show matching customers separately and require an explicit choice before creating another. Never auto-merge or treat an incomplete search as proof of uniqueness.
- **Bottom Sheets**:
  - **New Customer Sheet**: Name, Phone, optional Email → `POST /api/customers`. If server/search finds existing customers with the same phone, shows **Shared Phone Warning** listing matches (*"Use this customer"* or *"Create new customer anyway"*).
  - **New Vehicle Sheet**: Uppercase Registration Number (`KeyboardCapitalization.Characters`) + optional Make/Model → `POST /api/vehicles`.
  - **Edit Customer & Move Vehicle Sheet**: Edit name/phone/email (`PATCH /api/customers/{id}`), or move any vehicle to another customer (`PATCH /api/vehicles/{id}` with owner search; past jobs stay with previous owner). Customer updates require name and phone. Omit email to preserve it, send `"email":""` to clear deliberately, or construct an explicit JsonNull in a JsonObject. With `garageJson.explicitNulls=false` a nullable DTO field alone can omit the clear operation. Test unchanged, clear and replace on the wire. Vehicle writes require customerId and registrationNumber, with optional makeModel.

### Screen 9: New Job — Intake Details (Step 2 of 2)
- **Summary Strip**: Selected vehicle plate, customer name & phone, make/model + **Change** button.
- **Intake Form**:
  - Odometer (km, integer 0–9,999,999) — inline warning if lower than `vehicle.lastOdometerKm` (still allows saving).
  - **Interactive 8-Step Fuel Gauge** (`0 = Empty` to `8 = Full`, clearable, with haptic ticks).
  - Customer complaint, Requested work, Belongings in vehicle, Existing damage (multiline inputs, ≤2,000 trimmed characters each).
  - Expected handover date (Material 3 `DatePickerDialog`).
  - Every edit auto-saves to Room `intake_drafts` with the draft's stable `requestKey`.
- **Submit (`POST /api/jobs`)**:
  - Sends `{ requestKey, customerId, vehicleId, intake, expectedHandover }`.
  - Persist the exact submitted request and key before sending. On timeout show “We couldn’t confirm whether the job opened. Retry the same request.” Freeze edits until resolved.
  - On `409 Job.RequestKeyReused`, inspect the original submission and Job Book before permitting a new job. Never automatically replace the key.
  - On 201 or 200 replay, verify the returned job, retire the operation and draft together, then open guided capture once for the still-active intake flow.

### Screen 10: Job Detail — Overview, Actions & Intake Tab
- **API**: `GET /api/jobs/{jobId}`, `GET /api/jobs/assignees`, `POST /api/jobs/{jobId}/status`, `PUT /api/jobs/{jobId}/assignment`, `PATCH /api/jobs/{jobId}/intake`.
- **Pinned header**. Keep Back, plate, job number, status, delay badge, customer, vehicle, contact edit and dial actions above the scrolling content. The assignee, handover and opened summary, job actions and tabs scroll below it.
- **Work complete**. The job stays in the active list. All roles have read-only access to job details, evidence, work and approvals. Only an Owner or Manager may move the job back to In progress. Reopening invalidates the current completion for delivery. A saved completion may be delivered under existing delivery permissions. An earlier status-only move to Work complete requires reopening before staff can prepare the summary.
- **Quick Actions Bar** (hidden when Delivered/Cancelled):
  - Status move button(s) strictly from `job.allowedStatuses` (moving to `Cancelled` requires confirmation dialog; status moves omit `delayReason` so they never clobber another user's delay reason).
  - Delay reason selector (`None`, `WaitingForApproval`, `WaitingForParts`).
  - Assign mechanic sheet (desk roles only).
- **6 Swipeable Tabs** (`PrimaryScrollableTabRow` + `HorizontalPager`): **Intake**, **Photos** (shows `Photos · N` badge when queued), **Work**, **Documents**, **Notes**, **History**.
- **Intake Tab**: Displays recorded intake fields (and compact *"Not recorded: ..."* list for blanks). Desk roles tap **Edit intake** to edit in-place and save with `expectedRevision`.
- Intake edits use the same validation as Screen 9. Warn when the new reading is below `JobDetailDto.previousOdometerKm`, if present, while allowing the user to continue.
- **409 revision conflict** Compare original, mine and `current`. Keep theirs accepts the fresh record. Apply mine again overlays only explicitly changed fields on the latest record after review. Recheck allowed actions and send the actual `current.revision`. If current is absent, reload first. Handle repeated conflicts identically.

### Screen 11: Job Detail — Photos Tab, Guided CameraX & Photo Viewer
- **API**: `GET /api/jobs/{jobId}/photos` (loaded lazily when Photos tab activates; auto-renews expiring SAS links 30 s before `linksExpireAt` and at most once per 10 s on broken image load), `PUT /api/jobs/{jobId}/photos/{photoId}` (via WorkManager outbox), `DELETE /api/jobs/{jobId}/photos/{photoId}` (desk roles).
- **Guided Intake Banner / Full-Screen CameraX**:
  - Steps 1–6 (`FuelGauge → Front → Right → Back → Left → Damage`) with **Take photo**, **Flash**, **Skip**, and **Done**.
  - Tabletop foldables show CameraX preview in the upper pane and prompt/shutter/skip in the lower pane.
- **Photos Grid**:
  - Show all categories first, wrapping with the available width. Count saved photos and visible queued photos in `All`, `Outside`, `Damage`, `Fuel gauge`, `Other`.
  - Place matching photos or a category-specific empty message before **Take photo**, **From gallery** and **Guided intake photos**. A category applies to camera and picker. All prompts for a category afterwards. Free capture shows the same category choices.
  - Location rationale note (or *"Location is off"* when denied).
  - Grid tiles render the following states cleanly: `Preparing` (spinner), `Waiting/Uploading` (local thumbnail + progress badge), `Failed` (danger badge + error reason + Retry / Discard), `Blocked` (no preview or upload until authorized), `Saved` (Coil thumbnail + "No location" badge if `locationSource == None`).
- **Photo Viewer (Full-Screen)**:
  - Pinch-to-zoom full image (`viewUrl`, auto-followed by photo ID on link renewal).
  - Clock-mismatch warning banner if `phoneClockLooksWrong == true`.
  - Metadata sheet: Taken time + source (`camera time` / `phone clock`), Uploaded time, GPS coordinates + accuracy + source + **Open in Maps** (`geo:` intent), Taken by.
  - Owners, Managers and Advisers can remove photos after confirmation on editable jobs only. Work complete, Delivered and Cancelled jobs have a read-only gallery. Hide camera, import, guided capture, upload retry and server removal actions.

### Screen 12: Job Detail — Work, Estimates, Approvals & Handover Tab
- **API**: `GET /api/jobs/{jobId}/work`, `GET /api/favourites`, `POST /api/jobs/{jobId}/lines`, `PATCH/DELETE /api/jobs/{jobId}/lines/{lineId}`, `POST /api/jobs/{jobId}/lines/{lineId}/entries`, `POST /api/jobs/{jobId}/estimates`, `POST /api/estimates/{docId}/approval-requests`, `POST /api/approval-requests/{id}/resend`, `DELETE /api/approval-requests/{id}`, `POST /api/estimates/{docId}/approval`, `POST /api/jobs/{jobId}/completion`, `POST /api/jobs/{jobId}/delivery`.
- **Concurrency.** Apply §7 response shapes and revision rules. Drop stale results on job, role or workshop changes. Refresh detail, work, history and affected documents after writes. A reload cannot replace an unresolved request’s key or revision.
- **Revision conflicts.** On `409 Job.RevisionConflict`, `current` is a JobDetailDto even for a work command. Update the matching detail, then reload `GET /api/jobs/{jobId}/work` for fresh lines, estimates, permissions and revision. Keep the user’s edits separately. Block resubmission until the reload succeeds and the user reviews the differences. Never deserialize current as JobWorkDto.
- **Favourites.** Owners, Managers and Advisers can open the shared favourites editor from Work. Mechanics can pick permitted favourites with server price redaction. Keep workshop policy controls owner-only.
- **Totals Strip**: `Planned` · `Approved` · `Used so far` formatted in Indian rupees (`MoneyMath.formatRupees`) when `permissions.canSeePrices == true`; otherwise shows *"Prices are hidden from mechanics"* notice.
- **Banners**: `WaitingForApproval` / `CustomerDeclinedSome` warnings + per-line attention alerts (`UsedOnDeclined`, `UsedWithoutApproval`).
- **Parts & Labour Lines**:
  - Line cards show description (struck through + danger warning if `Declined`), kind, planned qty/unit, unit price & total (if visible), used qty, proposed by, status badge (`NotPriced`, `NeedsApproval`, `Covered`, `Declined`), plain-language `reasonNeeded` / `impactIfNotDone`, customer note/comment, completion-blocked warning (on `Completion.LinesNeedApproval`), and expandable recorded use entries.
  - Localize `line.need` for NewLine, MoreQuantity, HigherPrice, ChangedAfterDecline and UsedMoreThanApproved. Hide the hint for None. Hide Remove when entries exist, even if corrections net to zero. Handle `Line.HasWork` by refreshing the line.
  - **Add / Edit Line Bottom Sheet**: Favourite picker (stays linked only while kind/description/unit/price still match), Kind (`Part`/`Labour`), Description (trimmed, required), Quantity (validated by `MoneyMath.parseQuantity`, max 3 decimals), Unit (required), Unit price in rupees (if `permissions.canSetPrices`), Why it is needed & Impact if not done (each empty or 10–500 chars with plain-language example hint).
  - **Quantities and amounts.** Trim description (1–200) and unit (1–16). Send canonical decimal text with up to three fractional digits and magnitude ≤99,999.999. Planned and used quantities must be positive. Corrections may have either sign but cannot be zero. Reject invalid signs even if parseQuantity succeeds. Convert rupees exactly to integer paise (0–10,000,000,000), round each line half away from zero and sum line totals. Never use binary floating point for money.
  - Add `MoneyMath.parseRupees` and `rupeesInput` with exact integer or decimal arithmetic. Accept trimmed unsigned decimal text with optional grouping commas and one or two fractional digits when a point is present. Reject exponents, excess precision and overflow. Keep blank distinct from zero. Match web entry formatting (35050 paise → 350.50, 60000 → 600, null → blank). The web parser accepts at most eight whole digits. Also support the exact backend ceiling of 100000000 rupees so every valid stored price round-trips. Cover both boundaries, invalid inputs and round trips in MoneyMathContractTest.
  - **Record Used / Correction.** Optional note up to 300 characters for use, required reason of 3–300 characters for corrections. Confirm use on a declined line explicitly with `confirmDeclined=true`. Confirmation does not grant approval.
  - Reject corrections that make cumulative used quantity negative. On `Work.NegativeTotal`, reload current use, retain the draft and ask for a corrected quantity.
- **Estimates & Approvals Section**:
  - **Make estimate** button appears whenever `permissions.canSendForApproval` and waiting lines differ from the latest estimate's frozen `approvalLineIds` (or any asked line changed since `estimate.createdAt`).
  - Reasons are optional when saving a line. Before freezing an estimate or recording approval, every asked line needs both reasonNeeded and impactIfNotDone (10–500 trimmed characters each). Highlight missing fields on `Estimate.ReasonsMissing` and provide a route to edit eligible lines.
  - Freeze the supported active app language at the start of each estimate and completion command, matching the web client. Preserve that language on retry even after a locale change.
  - **Email approval link** requires canSendForApproval, customerHasEmail, customerPhoneUsable, an up-to-date answerable estimate with asked lines, no open request for that estimate and no eligible resend on the newest request. Explain missing contact details or stale lines. Offer **Record approval** only with canRecordApproval.
  - **Send again** additionally requires request.canResend and a document ID matching the current answerable estimate, with the same permission, contact, freshness and nonempty asked-line checks. **Cancel request** follows request.canCancel. A mechanic can only cancel a request they sent. On `Approval.CancelForbidden`, refresh permissions and history.
  - **Record phone, in-person or message approval.** Requires connectivity and canRecordApproval. Submit `approvedByName` (required, ≤160), `method` (Phone, InPerson or Message), optional `evidenceNote` (≤200) and `items` (1–200). Each requested line needs `jobLineId`, `decision` (Approved or Declined) and optional `note` (≤200). Reset on job or estimate change.
  - Approval request history (status, masked email, email delivery status, sent/opened/expiry times, `senderChangedContact` warning, **Send again** / **Cancel request** actions) + recorded approvals list (including `concern` warnings).
- **Completion & Delivery Section** (desk roles):
  - Shows completion summary version + total, or Delivered closed banner + external bill number.
  - Required `differenceReason` (3–500 chars) if final actual total differs from approved total; optional `externalBillNumber` (max 40 chars).
  - **Save completion summary.** Highlight `lineIds` on `Completion.LinesNeedApproval`. Declined use and quantities above coverage require resolution. Explain `Completion.NothingCharged` if nothing qualifies. Removed approved lines still contribute to the approved total when calculating a difference.
  - **Deliver and close job.** Require canCompleteAndDeliver, WorkComplete and a current completion with completedAt. Revalidate after edits. Only a successful delivery response closes the job.
  - On successful completion refresh job status to WorkComplete and clear the delay indicator from server state. Delivery cancels waiting approval requests. While work is complete, waiting customer approval links are unavailable. Reopening restores access only if the request remains valid. Delivery uses the existing bill number. Changing the bill requires reopening and saving a new completion. Live links with delete-after-delivery enabled end at the earlier of the existing end and the policy date. Refresh work, documents, links, alerts, history, detail and list after delivery.

### Screen 13: Job Detail — Documents & Share Sheet
- **API**: `GET /api/jobs/{jobId}/documents`, `POST /api/jobs/{jobId}/documents/preview`, `POST /api/jobs/{jobId}/documents`, `GET /api/documents/{docId}/pdf`, `POST /api/documents/{docId}/links`, `POST /api/document-links/{linkId}/shared`, `POST /api/document-links/{linkId}/resend-code`, `DELETE /api/document-links/{linkId}`.
- **Create Intake Receipt** (desk roles): Document language picker (9 languages), selectable thumbnail grid of uploaded photos, **Preview receipt** (opens native preview sheet with *"This is not an invoice"* banner), **Save receipt version** (idempotent `requestKey`).
- Preview and creation here support only `kind = Intake`. Initially select all uploaded photos and use the server’s defaultLanguage. Exclude local-only photos and respect explicit deselection. Preserve the selected order across preview and save.
- **Frozen Versions List**: Lists Intake, Estimate, and Completion versions (`v1`, `v2`, ...), author, time, language, `pdfReady` indicator, **Download / Print PDF** (native viewer / `PrintManager`), and **Share link**.
- Use the server filename convention `{prefix}-{safeJob}-v{n}.pdf`. Prefix is `intake-receipt`, `estimate` or `completion-summary`. Keep ASCII letters, digits and hyphens from the job number, falling back to `job`. Use separate private cache locations per document ID.
- **Share Link Bottom Sheet**: Recipient email (with *"Save email to customer"* toggle if missing/changed), Link lifetime (`1–60` days, prefilled from workshop defaults), Delete after delivery toggle + days (`1–60`), mandatory access-code email notice, **Create share link** → **Share from phone** (`Intent.ACTION_SEND`) & **Copy link**.
- **Active/Past Links**: Masked email, status (`Active`, `Locked`, `Expired`, `Deleted after delivery`, `Revoked`), ends-on date, code email status (`Queued`/`Sent`/`Failed`), **Resend access code**, and **Revoke link** (with warning that downloaded copies cannot be recalled). Distinguish temporary lock expiry from lockedUntilResend. Show PDF pending and refresh readiness. Use §4.6 for link recovery and code status.
- Offer resend and revoke only on live links (endedAt and revokedAt both null, still within endsAt). Refresh stale status before acting. When saveEmailToCustomer updates the customer, reload JobDetailDto and the Work contact flags.

### Screen 14: Job Detail — Notes & History Tabs
- **Notes Tab**:
  - Sticky bottom input bar (`imePadding`) with **Add note** — requires 1–4,000 trimmed characters, writes to Room `outbox_items` first (`noteId = UUID`), displays immediately as `Waiting` (or `Failed` with Retry/Discard), and merges seamlessly with `job.notes` once WorkManager confirms delivery.
- **History Tab**:
  - `GET /api/jobs/{jobId}/history` — chronological timeline formatting all 35 `JobEventKind` values and structured `JobFieldChangeDto` diffs (including rupee formatting and hidden-price redaction).
  - Mirror field normalization and formatting in `job-field-format.ts` with contract fixtures. Localize status, delay, fuel, quantities, dates, registration, lock reason and missing values. Resolve method for both document share/copy and approval methods. Format unitPricePaise as rupees only when authorized. Render priceChanged as a redacted change without either amount. Use a safe generic label for unknown private fields.

### Screen 15: Alerts Center
- **API**: `GET /api/alerts`, `POST /api/alerts/{id}/read`, `POST /api/alerts/read`.
- **Behavior**:
  - Use server `unreadCount` and refresh on open, sign-in, workshop activation, foreground, manual refresh and incoming or dropped push. The full center must work without Firebase or notification permission.
  - Displays all 6 `StaffAlertKind` variants with registration plate, job #, optional customer comment, and unread indicator.
  - Include estimateVersion, approvedCount and declinedCount when supplied, preserving zero. While push is unavailable or disabled, poll every 60 seconds only for a signed-in foreground workshop. Coalesce overlapping reads, respect cooldowns and cancel on background, switch or sign-out.
  - Top bar **Mark all read** action.
  - Verify current recipient and job access before marking read and opening Work. Apply §4.5 on notification taps. Accept 204 on both read endpoints and refresh unreadCount.

### Screen 16: Staff & Workshop Settings *(Owner Only)*
- **API**: `GET/PATCH /api/workshops/{id}`, `GET /api/workshops/{id}/members`, `PATCH/DELETE /api/workshops/{id}/members/{memberId}`, `GET/POST /api/workshops/{id}/invitations`, `GET/PUT /api/workshop/document-settings`, `GET/PUT /api/workshop/work-settings`, `GET/POST /api/favourites`, `PUT/DELETE /api/favourites/{favouriteId}`.
- **Sections** (single hub with drill-down on phone; two-pane master-detail on foldables):
  1. **Team & Invitations**: Invite form (email + role), active/removed members list (inline role change, remove with confirmation preventing self/last-owner removal), pending invitations list.
  2. **Ageing & Shared Document Defaults**: Job ageing alert days (`1–365`), default link lifetime (`1–60` days), delete-after-delivery default + days (`1–60`).
     - Profile editing here is ageing-only. Load the latest `GET /api/workshops/{id}` before saving. PATCH the complete profile with unchanged name, phone, address, timeZone and documentLanguage plus the edited jobAgeingDays. A sparse update fails validation. Preserve the edit on failure and never fill missing fields with defaults.
  3. **Estimates, Approvals & Favourites**: Approval link lifetime (`1–14` days), *"Hide prices from mechanics"* switch, and Favourite Parts & Labour list (Add/Edit bottom sheet with kind, description, unit, price, optional 10–500 char reason/impact; Remove with confirmation).

### Screen 17: App Preferences
- Existing SettingsScreen provides System, Light and Dark modes, five palettes, nine languages and font licensing. Add CameraX notices from `assets/camera-licenses.txt` with the camera integration.

---

## 6. Critical Flows (Sequence Diagram Inputs)

Model these flows including cancellation, stale responses and recovery.

1. **Cold start.** Load appearance and complete interrupted logout cleanup. For an eligible remembered session, check the pending marker, rotate once under §3.2 and verify identity through `GET /api/auth/me`. Otherwise require sign-in. Resolve a pending invite, setup or selection before loading workshop data.
2. **Switch workshop.** Pause the outgoing scope, invalidate its views, serialize a target-workshop refresh, commit the validated successor according to remember preference, then reload permissions, alerts and eligible work. Reject old callbacks.
3. **Sign out.** Count across workshops and confirm draft loss. Lock immediately, isolate pending records, complete local cleanup, then attempt scoped remote revocation as in §3.2. Test sign-out during rotation and compression.
4. **Intake.** Persist the draft, freeze the online submission and send once. On uncertain outcome reconcile with the same key and payload. Handle 201 and 200 replay identically. Open guided capture once.
5. **Concurrent edit.** On `409 Job.RevisionConflict`, compare against the returned record or reload it. Keep theirs or review and merge only edited fields using the current revision. Repeat on another conflict.
6. **Capture.** Reserve PREPARING, extract evidence and compress, atomically finalize both files, mark WAITING and schedule a scoped worker. Claim, authorize, send exact multipart data, verify the saved ID and clean up. Recover interrupted boundaries under §§4.2–4.4.
7. **Estimate and decision.** Freeze the estimate and read the returned document and work. Branch to either email request and customer web decision, or a staff-recorded decision submitted online. The latter requires no subsequent customer web answer. Refresh the server’s coverage and alert state.
8. **Handover.** Record use by entryId. Save completion by requestKey, resolve uncovered lines and differences, then deliver against the latest revision. Refresh the closed job and frozen documents.
9. **Notification.** Dispatch a recipient-bound hint after alert commit. Verify the current binding and fetch server alerts before rendering. Revalidate on tap, mark read and open Work only if still authorized.

---

## 7. API Timeout, Idempotency & Error Handling Contract

### 7.1 Transport, responses and timeout profiles

Extend GarageApi beyond the scaffold’s JSON GET/POST. Support PATCH, PUT, DELETE with or without a body, multipart and streamed PDFs. Keep strict relative paths, separate encoded query parameters, one-shot commands and no automatic redirects or connection retries. Use a separate HTTPS image client for approved signed storage origins, without bearer headers, disk caching or URL logging.

**Route convention.** API paths throughout this document are wire paths. BuildConfig.GARAGE_API ends with `/api/`. Pass `jobs/$id/work` to GarageApi, without the leading slash or api prefix. Keep query parameters separate. For line removal use Retrofit `@HTTP(method = "DELETE", hasBody = true)` with a relative URL and JSON `@Body` carrying expectedRevision. Use the same form for any other body-bearing DELETE, including proposed token removal. Keep bodyless DELETE routes distinct.

| Command | Success | Body to decode |
|---|---|---|
| Create workshop | 201 first save, 200 replay | CreateWorkshopResponse with a freshly issued session |
| Open job | 201 first save, 200 replay | JobDetailDto |
| Upload photo | 201 first save, 200 replay | JobPhotoDto |
| Create intake receipt | 201 first save, 200 replay | DocumentVersionDto |
| Create estimate or save completion | 201 first save, 200 replay | WorkDocumentResult containing `{document, replayed, work}`. Apply nested work. |
| Line change, work entry, approval action or delivery | 200 | JobWorkDto |
| Add note | 201 | JobNoteDto |
| Sign-out, password reset confirmation, mark alerts read, remove photo or member, mark link shared or revoke link | 204 | No JSON decoding |

Send `expectedRevision` on intake, status, assignment, line creation and edits, line deletion (JSON body), receipt creation, estimate, completion and delivery. Carry the preview’s jobRevision into receipt creation and re-preview after a conflict. Entries use entryId. Notes and photos have independent IDs and do not advance job revision.

Use standard connect and write defaults unless overridden. Overall call deadlines include the entire exchange.

- **Standard API calls including notes**: Connect `8 s`, Read `18 s`, Write `12 s`, Call `28 s`.
- **Document / PDF / Estimate / Completion / Delivery calls**: Read `30 s`, Call `40 s`.
- **Photo multipart upload (`PUT /api/jobs/{jobId}/photos/{photoId}`)**: Write `90 s`, Read `30 s`, Call `120 s`.

### 7.2 Idempotency Keys
Create a fresh UUID per intentional operation. Before transmitting a keyed online command persist its frozen request under §4.2. Notes and photos use their outbox records. Mark uncertain results unresolved, including malformed success bodies. On restart or return to the same authorized membership, reconcile against server state or offer an explicit retry with the identical key and payload. Never schedule online-only operations in WorkManager. For unkeyed commands reload and reconcile before asking the user to act again.

After confirmed success, retire the operation and remove its private request data. After definitive rejection, allow correction and a new key when the submitted payload changes. A timeout, screen recreation or refreshed revision alone never starts a new operation.

| Operation | Key | Replay identity and lifecycle |
|---|---|---|
| Create workshop (`POST /api/workshops`) | `requestKey` | Before a membership exists, seal the submitted name, phone, address and key for the signed-in account. Check memberships after a lost reply. A retry uses the original body even after an empty check. |
| Open Job (`POST /api/jobs`) | `requestKey` | Freeze customerId, vehicleId, intake, expectedHandover and optional assigneeMemberId. Start over only before submission or after reconciliation. |
| Add Note (`POST /api/jobs/{id}/notes`) | `noteId` | Preserve job, member and body. On `409 Job.NoteIdTaken`, reconcile the saved note by ID, author and text. Surface mismatches for review without overwriting the server or automatically generating a new ID. |
| Upload Photo (`PUT /api/jobs/{id}/photos/{photoId}`) | `photoId` | Same job, member, kind, SHA-256, byte count, dimensions and normalized evidence. Reuse both files. Reconcile `409 Photo.IdTaken` without generating another ID. |
| Create Intake Receipt (`POST /api/jobs/{id}/documents`) | `requestKey` | Same jobId, kind Intake, expectedRevision, normalized language and ordered distinct photoIds. Preserve preview order through retries. |
| Create Estimate (`POST /api/jobs/{id}/estimates`) | `requestKey` | Same jobId, expectedRevision and language. |
| Save Completion (`POST /api/jobs/{id}/completion`) | `requestKey` | Same jobId, expectedRevision, language, differenceReason and externalBillNumber. |
| Record Work Use (`POST /api/jobs/{id}/lines/{lineId}/entries`) | `entryId` | Preserve job, line, member, quantity, kind, reason and confirmation. A second intentional identical use gets a fresh ID after success. |

### 7.3 Error Mapping
- Never show raw HTTP bodies, stack traces, or exception messages.
- Extend ApiFailure to retain typed `PublicError.code`, safe field codes from `errors`, optional `current`, `lineIds` and retry metadata. Validate the returned record against the active scope. Distinguish revision conflicts from key collisions and missing approval coverage.
- Generate an explicit allowlist from dotted codes to compiled string IDs for all nine languages. Include generic fallback for unknown or malformed errors. Never render server descriptions directly.
- Parse Retry-After seconds or HTTP dates, including on `429 RateLimit.Exceeded`. Disable affected submits until eligible and propagate cooldowns to queued work.
- Treat `503 RateLimit.Unavailable` as temporary service unavailability. Preserve input, honor Retry-After and offer a later retry without suggesting the credentials are invalid.

---

## 8. Quality, Compliance & Verification Requirements

Every implementation PR must keep all existing Android guardrails green (`bun run check:mobile` and `bun run check:android`):

### 8.1 Static analysis and size caps

- `InspectKotlin.java` (Kotlin PSI): max **500** lines/file, **80** lines/function, **6** params/function, **4** nesting levels, **140** chars/line; zero `view-io`, `feature-import`, `unsafe-log`, `literal-theme`, `unlocalized`, or invalid suppressions.
- `ktlint` (`ktlint_official`), `detekt` (`maxIssues: 0`, `warningsAsErrors: true`), Kotlin `allWarningsAsErrors = true`, Android Lint (`warningsAsErrors = true`, `abortOnError = true`).

### 8.2 Dependency locking, licenses and release shrinking

- Pin dependencies and build plugins in the version catalog. Keep lockAllConfigurations enabled. Resolve all supported app and benchmark configurations with `--write-locks`, review and commit module lockfiles. The Google Services plugin is not used; Firebase options are Gradle properties compiled into `BuildConfig`, so configuration toggles runtime enablement only and both modes resolve identical dependencies. Run both modes from clean checkouts with lock updates disabled and assert identical lockfiles and runtime coordinates. Use matching non-production test configuration for configured CI builds.
- When CameraX is added, include the `libyuv` BSD-3-Clause notice in `app/src/main/assets/camera-licenses.txt` and allowlist `androidx.camera:camera-core` (`BSD-3-Clause`) in `licences.py` (matching IntelliBill's pattern).
- Extend `scripts/quality/mobile/android/licences.py` before adding Google artifacts. Keep cache-first lookup and strict coordinate validation. Route AndroidX, com.google.firebase and com.google.android.gms artifact groups to Google Maven, with reviewed repository mappings for additional groups. Resolve parent metadata by its own coordinates. Test cold and warm caches. Never use arbitrary repository URLs from a POM.
- Review the actual locked runtime artifacts and their license declarations. Require explicit review for missing, proprietary or unfamiliar terms. Scope exceptions to reviewed coordinates and declarations, document attribution and ship required notices. Do not blanket-approve Google groups. Prefer Android platform location APIs unless a separate location dependency is justified.
- Keep R8 and resource shrinking enabled. Inspect merged consumer rules, missing-class diagnostics and release mappings. Exercise minified staging with Retrofit, OkHttp, serialization, Room migrations, WorkManager worker recreation, CameraX, Coil, FileProvider and GarageMessagingService as each lands. Verify production APK contents. Wire targeted rules through `proguard-rules.pro` only where demonstrated necessary. Avoid global keep or warning suppressions.

### 8.3 Asset generation and localization

- Every new user-visible string must be added via `src/mobile/web-strings.json` (preferring existing web i18n keys) or `src/mobile/native-strings.json` (all 9 locales) and regenerated with `bun scripts/quality/mobile-assets.mjs`.
- Before importing dynamic keys, extend `mobile-assets-strings.mjs` and its tests. Keep the existing rejection of raw format directives. Accept only named placeholders such as `{{ days }}` with simple identifiers and optional inner whitespace. Define stable per-key argument order from the English reference and lock it in a tested mapping. Require the same names and occurrence counts across all nine locales while permitting reordered text.
- Generate indexed Android string arguments (`%1$s`, `%2$s`, etc.) by name, reusing the index for repeated names. Preformat localized dates, counts and amounts before substitution. Escape literal percent signs in formatted resources and retain Android/XML escaping. Reject malformed braces, embedded expressions, missing or extra parameters and mixed format syntax. Keep static strings unchanged.
- Test generated and compiled values for jobs.ageing, jobs.dueOn, work.estimateWaiting, documents.versionBadge and multi-argument alerts. Include reordered, repeated, malformed and percent-literal fixtures. Run the generator, its check mode and the Android resource build. Never edit generated XML by hand.

### 8.4 Test discovery and execution

- Both JVM and connected reports are checked by `reports.py`. Match the class name to the Kotlin file stem. Use unique plain identifiers in `@Test fun caseName()` declarations and keep the reported method name identical. Avoid backtick names, skipped tests, parameterized names and runner-generated cases unless the verifier is updated and tested in the same change. Use table-driven cases inside named test methods.
- **JVM Unit Tests (`app/src/test`)**: `MoneyMath` contract, `AdaptiveLayout` foldable geometry, `RefreshCoordinator` rotation/coalescing, `PhotoPipeline` step-down & evidence rules, `OutboxSender` retry/backoff/isolation, `JobWork` estimate staleness & idempotency, `GarageApi` MockWebServer tests.
- **Instrumented / Compose UI Tests (`app/src/androidTest`)**: `FoldableTransitionTest` (compact ↔ expanded ↔ book fold ↔ tabletop fold ↔ locale switch ↔ `2.0x` font scale during active form editing), `StartupTest` under `ResponsivenessRule` (StrictMode main-thread I/O detection), `SecureStorageTest` (Keystore encryption), Room outbox DAO tests.
- **Macrobenchmark & Baseline Profiles (`:benchmark`)**: Refresh `startup-prof.txt` and `baseline-prof.txt` as major screens land, verified by `profgen dumpProfile --strict` in `reports.py`.

### 8.5 Release acceptance scenarios

Run connected UI tests and measured benchmarks separately from build and JVM checks. Record device, app variant, test result and benchmark measurements. Include a physical foldable and builds with and without Firebase.

1. Remove a mechanic’s assignment during viewing and uploading. Verify restricted UI clears and the original uploader cannot silently change.
2. Race two 401 reads, a worker and workshop switch. Verify each token is consumed at most once, no stale state appears and memory-only sign-in leaves no credentials after process death.
3. Sign out during preparation with work across two workshops. Sign another member into the same phone. Deliver a delayed push, compression result and unregister request. Verify isolation and correct counts.
4. Drop replies after committing jobs, notes, photos, receipts, estimates, completions and entries. Assert one operation on retry and two entries for two intentional identical uses. Verify 204 responses, nested work, multipart evidence, photo order and query names against Garage.
5. Advance a job through multiple revisions. Verify unrelated fields survive reapplication and blocked line IDs match the server. Cover declined use, nothing charged and stale completion.
6. Kill the process at each file, Room, claim, scheduling and cleanup boundary. Restore with and without a remembered session. Verify no stuck claims, leaked files, duplicate uploads or skipped server cooldowns.
7. Fold, rotate, resize, change locale and apply 2× text during intake, capture, approval and sharing. Verify focus, visible controls, state and zero duplicate submissions. Check localized errors in all nine languages.
8. Exercise invitation verification, denied camera and location permissions, PDF pending, uncertain link creation, canceled sharing and failed code email. Verify recipient isolation, revocation and deduplication in backend tests and alert refresh without push.
9. Verify unverified-email recovery, cold and warm invites, workshop selection without an active membership, ageing-only full profile updates, post-closure notes, rejection of new photo uploads and removal, continued access to saved photos, and conflicting note IDs. Confirm a work conflict reloads the work DTO even when current is present.
10. Test missing estimate reasons, negative corrections, removal with recorded use, resend and cancellation permissions, rejection of a changed bill number at delivery and links with and without deletion policies. Confirm expected document versions and filenames.
11. Run the release checks in both Firebase modes. Confirm polling fallback, job reassignment before dispatch, role changes, tenant isolation, deterministic locks, expected test discovery, localized interpolation and minified startup.

---

## 9. Android implementation stages

Build in the order below. Each stage ends in a usable workshop workflow. Keep incomplete destinations hidden until their owning stage. The original six packages remain traceable as two work packages per stage.

| Stage | Ownership | Work packages | Exit demonstration |
|---|---|---|---|
| **1. Secure access and job intake** | Screens 1–10, History on 14 and Preferences on 17 | Authentication and shell → Job Book and intake | An adviser signs in, selects the correct workshop, opens one job despite a lost response, assigns it to a mechanic and reviews the audit trail. |
| **2. Photo evidence, work and handover** | Screens 11–12, Notes on 14 and the outbox strip on 6 | Photos and offline queue → work, approvals and handover | A mechanic captures evidence without connectivity. The adviser obtains approval, records actual use and delivers a job with a reconciled completion summary. |
| **3. Documents, workshop administration and release** | Screens 13, 15 and 16, plus final integration across all screens | Documents and administration → alerts, push and release verification | Staff issue and share a frozen receipt, owners manage staff and policy, and recipients open authorized alerts with or without push. The complete Android app passes release checks. |

Apply §§1–3, 7 and 8 throughout. Stage 1 defines the capture handoff. Stage 2 activates it and adds the outbox to the shell. Stage 3 integrates document sharing and alerts and verifies all eleven acceptance scenarios.
