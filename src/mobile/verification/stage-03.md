# Stage 3 Android verification

Tested locally on 18 December 2026 with the uncommitted Stage 3 changes on top of `2c077a1` (PR #7).
The checks used synthetic data and a loopback Garage API. No Firebase project, customer mailbox, production host or
distribution signing key was involved, so nothing here proves delivery of a real FCM message. See
[Remaining checks](#remaining-checks) before any release claim.

## Repeat the automated checks

From the Garage repository root with JDK 21 and one booted Android device, run

```sh
python3 eng/bootstrap-packages.py
bun run --cwd src check:mobile
bun run --cwd src check:android
(cd src/mobile/android && ./gradlew :app:connectedDevelopmentDebugAndroidTest)
python3 scripts/quality/mobile/android/reports.py connected
(cd src/backend && dotnet build Sankrav.Garage.slnx -c Release)
(cd src/backend && dotnet test --solution Sankrav.Garage.slnx -c Release --no-build)
```

For the configured Firebase mode, add the four `<flavour>.firebase.*` properties from the
[mobile README](../README.md#stage-3-documents-alerts-and-push) to any Gradle command. Dummy values in the right
format are enough to build and start the app.

## Results for this revision

- `check:mobile` passed 15 and 9 checks and verified the nine localized resource sets.
- `check:android` passed for 284 handwritten files and 420 JVM tests on `developmentDebug`, with ktlint, detekt and
  Lint clean. The licence check verified 241 runtime coordinates, including `com.google.android.datatransport` from
  Google Maven. The unconfigured staging and production APKs built at 8,024,660 and 8,024,652 bytes (about 3.87 MB
  download each).
- Before the review rounds below, the Pixel 10 Pro Fold emulator (API 36, `sdk_gphone64_arm64`) passed all 81
  connected `developmentDebug` tests and the report verifier confirmed they ran. **The connected tests have not been
  re-run since the review fixes** (Staff now uses a hub on phones, and `StageThreeScreensTest` was updated to match).
- Configured Firebase mode: `assembleStagingRelease` and `lintStagingRelease` passed with `PUSH_CONFIGURED = true`
  and R8 enabled. A configured `developmentDebug` build started cold in 565 ms with no crash or Firebase error.
- The backend built with no warnings and all 545 tests passed (Domain 184, Application 71, Api 130, Integration 160). Two
  pre-existing flaky integration tests (a test email recorder race and the runtime-role guard test under load) were
  fixed; twelve loaded runs of the integration project then passed 160/160.

## Evidence by requirement

| Requirement | Evidence |
| --- | --- |
| S3-01 Frozen documents | `DocumentsModelTest`: a 500 after the receipt send leaves one pending receipt; the explicit retry sends a byte-identical body with the same key and the chosen photo order. A first-attempt 503 rate limit leaves nothing pending. A pending PDF is marked preparing and never downloaded. A ready PDF streams to a private file; a non-PDF reply is refused. |
| S3-02 Print and share | `DocumentsModelTest`: a chooser result for another token records nothing; the right token and Copy are each recorded once. A 502 on link creation sends once, reloads the list and shows the reconcile notice. `PdfStore` clears on startup, workspace change and sign-out. |
| S3-03 Owner settings | `StaffModelTest`: the ageing save sends the full profile with only `jobAgeingDays` changed; out-of-range values send nothing; non-owners never load staff data. `StageThreeScreensTest` checks the last Owner cannot be removed. |
| S3-04 Alerts without push | `AlertsModelTest`: polling only while push is unavailable and only in the foreground; overlapping refreshes merge into one follow-up read; a tap for an alert no longer listed opens nothing. |
| S3-05 Backend push | `PushRegistrationIntegrationTests`: identical replay keeps one binding; another workshop is refused; unregister removes only the caller's own binding, so a stale delete cannot remove a newer one; the runtime role cannot touch another workshop's push rows. `PushDispatchIntegrationTests`: removal, role change and sign-out delete bindings; a revoked session family, an inactive member and a mechanic moved off the job get no push; a re-planned alert is never sent twice to one binding. |
| S3-06 Android push | `PushRegistrationTest`: a stale or foreign binding is dropped before any API read; only an unread visible alert is shown; sign-out deletes the binding with the outgoing bearer and clears the device. Notifications are keyed by alert ID, so a duplicate replaces rather than adds. |
| S3-07 Release | This file. |

## Design review

`StageThreeScreensTest` rendered Documents, Alerts and Staff at 360 dp in light and dark, at 2× text, and Staff
unfolded at 884 dp. Review found and fixed a job number lost at 2× text, a truncated role picker, day labels that
overflowed their fields and a mislabelled refresh action. Local review record
`.unslop-anything/visits/2026-12-18-0558-android-documents-alerts-staff.md`.

## Review follow-up

An independent review of the whole diff found no backend defects and four Android push issues, all fixed:

- A workspace switch or sign-out during push registration could end the registration loop for the rest of the
  process. `StaleScope` is now caught, and `PushRegistrationTest` registers the next workspace after the switch.
- A push read interrupted by a workspace change could throw out of `onMessageReceived` and crash the app. The read
  now ends quietly and the service guards the call. A test drops the push without showing anything.
- Sign-out cleared the stored binding before the remote delete, so the phone never sent its own DELETE (the server
  still removed the binding at sign-out). The outgoing binding ID is now kept in memory for that call.
- Signing out started Firebase for people who had never allowed notifications. It now returns early when Firebase
  was never initialised.

Both new tests failed with the fixes removed and passed with them restored.

Three further review rounds on 18 December fixed, among others: sign-out no longer waits on FCM; notification taps
survive recreation, open Work on a cold start, and never route on a failed read or another person's binding; push
registration cannot commit for an ended workspace or unregister the next user's token; PDF downloads stream, stop at
the size limit, cancel through `Call.cancel()` and never survive a sign-out; Staff Favourites is an inline list;
the dispatcher isolates workshops, claims in batches of 10, abandons stale `Sending` claims after 15 minutes, records
under row locks and deletes refused bindings in binding-ID order. A cold-start token callback waits up to 18 s
(data pushes 8 s); a binding forgotten on a workspace switch is deleted again at that account's next sign-out, which
the server ignores. Both trade-offs were accepted.

## Dependencies and licences

`firebase-messaging` 26.0.3 adds Google Play services and Firebase client libraries under the Android Software
Development Kit License, and a DataStore copy of Protocol Buffers under BSD-3-Clause. Each coordinate has its own
reviewed exception in `licences.py`. Notices ship in `assets/firebase-licenses.txt` and appear under
Settings → Library licenses. `app/lint.xml` ignores `MissingFirebaseInstanceTokenRefresh` for the messaging service
only: version 26 deprecates `onNewToken` and the service implements its replacement, `onRegistered`.

## Remaining checks

- Real FCM delivery with a Firebase project: registration, a data message while the app is killed, in the background
  and in the foreground, a tap from the lock screen, and token rotation.
- [§8.5](../SPEC.md#85-release-acceptance-scenarios) cases 1, 2, 3 and 6 across process death on physical hardware, including a delayed push after a different
  person signs in on the same phone.
- The system print dialog, real share targets and a PDF viewer on hardware.
- TalkBack across the three new screens.
- Baseline profiles (`baseline-prof.txt`, `startup-prof.txt`) are still the Stage 2 profiles: they have no Stage 3
  rules and were not regenerated, and no Macrobenchmark run is recorded for Stage 3.
- Re-run the 81+ connected tests on the foldable emulator after the review fixes.
- Binding removal on workshop switch and password reset is implemented in `PushBindingPersistence` but has no
  dedicated integration test yet.
- After applying the push migration, re-run the grants in `scripts/db/local-garage-role.sql`. The backend keeps no
  cleanup job for `push_deliveries`. A crash in the middle of a send loses that push: the claim is marked
  `Abandoned` after 15 minutes and never resent, so a push is never sent twice.
