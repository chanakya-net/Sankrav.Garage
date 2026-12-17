# Sankrav Garage Android client architecture

## Ownership and foldable posture

Android owns a native Kotlin and Jetpack Compose application under `src/mobile/android/` talking to the Sankrav Garage
API. Shared inputs are domain contracts (`tests/contracts/`), web design tokens, typography, brand icons, and the 9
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

## Root, session and features (Stage 1)

- **One activity, one router.** `MainActivity` is `singleTop`, edge to edge and secure. The launch intent is routed
  once per `AuthModel` (again after process death until the invitation is settled, tracked by a saved flag, never the
  token) and warm links arrive through `onNewIntent`. `InvitationLinks` accepts only the configured host and exact
  path with exactly one well-formed token; repeated taps on the same invitation change nothing.
- **State owners.** `GarageModel` renders `SessionState` (restoring, signed out, setup, selection, active, locked)
  and owns the destination, the intake task, the switcher, sign-out counts and lock retry. Each flow has one model in
  the activity's `ViewModelStore`: `AuthModel`, `WorkshopModel`, `JobsModel` and `IntakeModel`. Typed text is
  snapshot state in the model; passwords, codes and invitation tokens never reach saved state.
- **Epoch resets.** Whenever the workspace epoch changes (sign-in, switch, role change, sign-out) the root calls
  `reset()` on every feature model through `ShellHooks`, so no result from the previous workspace can repaint the new
  one. Sign-out clears features before any I/O, then the coordinator locks, cleans up and revokes.
- **Cross-feature events.** Features never import each other. The root opens the job a finished intake created and
  raises `GarageState.capture` once per confirmed intake that asked for guided capture; Stage 2 consumes it and
  dispatches `CaptureHandled`. New destinations are added to `Destination` with the roles that may see them.
- **Layout.** Pre-shell screens use `resolveLayout(navigation = false)` with the brand companion beside sign-in; the
  shell resolves the area below its top bar with navigation and hands destinations the layout in their own coordinates.
  The keyboard pads panes, never the whole window, so it cannot collapse a two-pane layout.

## Security and shared-phone safety

- **Screen privacy**: `MainActivity` sets `WindowManager.LayoutParams.FLAG_SECURE` to prevent screenshots and recents
  previews of customer/vehicle data on shared workshop phones. Only an opted-in local `developmentDebug` build
  (`-Pdevelopment.allowScreenshots=true`) skips it; every other variant compiles `ALLOW_SCREENSHOTS = false`.
- **Encrypted local storage**: `AndroidSecretStore` encrypts durable installation secrets with an `AndroidKeyStore`
  AES-256-GCM key bound by key-name AAD, written atomically with `AtomicFile` and `fd.sync()` inside `noBackupFilesDir`.
- **No backups or device transfer**: `AndroidManifest.xml` disables `android:allowBackup` and `data_extraction_rules.xml`
  excludes `root`, `database`, `sharedpref`, and `file` from both cloud backup and device transfer.
- **Encrypted transport**: `usesCleartextTraffic="false"` and `network_security_config.xml` prohibit cleartext in all
  staging and production builds. Only the `development` flavor allows cleartext to loopback (`10.0.2.2`, `127.0.0.1`).
- **One-shot API commands**: `GarageApi` disables OkHttp connection retries and redirect following, validates every
  request path as a strict relative path, and maps server errors through safe problem codes (`ApiFailure`) without
  exposing raw exception text or logging credentials.

## Recovery on a shared phone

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
4. **Gradle lockfiles, license check, and release verification**: `lockAllConfigurations()`, `licences.py`, and
   `reports.py` verifying R8 optimization, manifest flags, privacy XML, and `profgen` baseline profiles.
