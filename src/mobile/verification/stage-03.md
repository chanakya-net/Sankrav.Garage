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
- Before the 18 December review fixes, the Pixel 10 Pro Fold emulator (API 36, `sdk_gphone64_arm64`) passed all 81
  connected `developmentDebug` tests and the report verifier confirmed they ran. **The connected tests have not been
  re-run since the review fixes** (Staff now uses a hub on phones, and `StageThreeScreensTest` was updated to match).
- Configured Firebase mode: `assembleStagingRelease` and `lintStagingRelease` passed with `PUSH_CONFIGURED = true`
  and R8 enabled. A configured `developmentDebug` build started cold in 565 ms with no crash or Firebase error.
- The backend built with no warnings and all 545 tests passed (Domain 184, Application 71, Api 130, Integration 160). Two
  pre-existing flaky integration tests (a test email recorder race and the runtime-role guard test under load) were
  fixed; twelve loaded runs of the integration project then passed 160/160.

## Design review

`StageThreeScreensTest` rendered Documents, Alerts and Staff at 360 dp in light and dark, at 2× text, and Staff
unfolded at 884 dp. Review found and fixed a job number lost at 2× text, a truncated role picker, day labels that
overflowed their fields and a mislabelled refresh action. Local review record
`.unslop-anything/visits/2026-12-18-0558-android-documents-alerts-staff.md`.

## Accepted trade-offs

A cold-start token callback waits up to 18 seconds and a data push up to eight. A redundant binding deletion at the next sign-out after a workshop switch was accepted.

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
- Record a Macrobenchmark run for the release.
- Re-run the 81+ connected tests on the foldable emulator after the review fixes.
- Check binding removal on workshop switch and password reset.
- After the push migration reapply grants in `scripts/db/local-garage-role.sql`. Plan retention for `push_deliveries`. At-most-once delivery can lose a push if a worker crashes during sending.
