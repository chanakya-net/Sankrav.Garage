# Stage 2 Android verification

Tested locally on 18 December 2026 with the Stage 2 changes on top of `51a09ab` (PR #6).
The scenarios used synthetic data, a loopback Garage API, PostgreSQL, private Azurite storage and Mailpit.
The interruption and picker checks used an isolated HTTP fixture on a separate API 33 emulator.
No real customer mailbox, production host or distribution signing key is needed for these checks.

## Repeat the automated checks

From the Garage repository root with JDK 21 and one booted Android device, run

```sh
python3 eng/bootstrap-packages.py
bun run --cwd src check:mobile
bun run --cwd src check:android
(cd src/mobile/android && ./gradlew :app:connectedDevelopmentDebugAndroidTest)
python3 scripts/quality/mobile/android/reports.py connected
(cd src/backend && dotnet test --solution Sankrav.Garage.slnx)
```

The unit and connected report checks compare individual test methods with the source tree. Inspect the JUnit XML
under `src/mobile/android/app/build/test-results/testDevelopmentDebugUnitTest/` and
`src/mobile/android/app/build/outputs/androidTest-results/connected/`. Lint, ktlint and detekt reports are under
`src/mobile/android/app/build/reports/`. The build also checks the staging and production release APKs, including
shrinking, privacy settings, dependency licences and compiled profiles. The profile recording task in the
[verification guide](README.md) covers startup and opening preferences.

## Results for this revision

- `check:mobile` passed 24 checks and verified the nine localized resource sets.
- `check:android` passed for 241 handwritten files and 321 JVM tests on `developmentDebug`. The licence check
  verified 196 runtime coordinates. The staging and production APKs contained the camera and checker-qual notices,
  compiled profiles and restricted network and backup settings. The recorded profiles contained 1,400 startup
  rules and 1,497 baseline rules.
- The API 33 emulator passed all 65 connected `developmentDebug` tests. The report verifier confirmed execution.
  A copy of the minified staging APK signed only for this emulator reached Sign in. The release outputs remain unsigned.
- All 448 backend tests passed, including 122 integration tests.

## Evidence collected

| Scenario | Observed result |
| --- | --- |
| Existing installation | The Room migration test upgraded version 1 with an intake draft and a sealed pending operation. Both survived. The version 2 to 3 migration also retained queued evidence and its outstanding deadline. |
| Camera unavailable | With camera permission denied on a Pixel 10 Pro Fold API 36 emulator, Retry, From gallery, Skip and Done remained available. |
| Capture and posture | Skipped fuel gauge, granted one-time camera access and captured the front using the emulated camera. The prompt advanced to the right side, stayed there in half-open posture and the grid showed the saved Outside image. |
| Offline shift change | Queued a note and a generated test JPEG on an assigned job in airplane mode on API 33. The outgoing count was two. Signed out and force-stopped the app, restored connectivity, then signed in as the owner. Neither local item appeared and neither had reached the API. |
| Lost assignment | Removed the assignment and signed the mechanic back in. Both items became BLOCKED. After reassignment and explicit retries, the API returned exactly one note and one photo with the original member ID. |
| Hidden prices and drafts | The mechanic received a null planned total and unit price. Work showed the hidden-price banner. Notes retained the selected tab, unsent text and input focus across open, closed and reopened emulator postures. |
| Estimate and handover | The Android client created an estimate for 2 L at ₹600/L, generated an approval email captured by Mailpit, then recorded a phone approval. Two separate 1 L uses and a −0.5 L correction yielded ₹900 against ₹1,200 approved. The original run allowed a new bill at delivery. The subsequent Work complete lock supersedes that behaviour. See the review checks below. |
| Closed job | Delivered and Cancelled jobs allow notes and photo viewing. New uploads and removal return 409 for both statuses. Repeating an identical saved upload returns 200 without adding another photo. |

The local shift scenarios exercised the Android services through temporary instrumentation. They require the local
stack and are separate from the permanent connected suite. For a handover retest, first verify that the local API
routes mail to Mailpit. Use a dedicated test workshop with an owner and a mechanic, assign a job to the mechanic
and hide prices in workshop work settings. Keep the job open on the phone before taking it offline. Verify server
results through a second signed-in client. Never include credentials, approval links or signed photo URLs in reports.

## Review follow-up

- In one free-camera session on API 33, the test fixture received six distinct, digest-verified JPEG uploads.
  The first two went to Outside. Switching to Damage immediately after the second shutter press changed only
  the next two photos. Selecting All and choosing Fuel gauge after the fifth shot also filed the sixth there
  without another prompt. Done returned to Photos with Fuel gauge selected and counts of 2, 2 and 2.

- Captured an emulated CameraX Compose photo after supplying a simulated location. Waited over ten seconds
  at the category sheet. The upload included the device location, a 1,392 × 1,856 JPEG and a preview.
- Selected two files together in the Android system picker. Both had an EXIF time with a UTC offset and no GPS.
  The recent file received the device fix. The file dated one day earlier kept location source None. The fixture
  verified the transmitted SHA-256 against each uploaded JPEG.
- Held an in-flight note request at the local fixture and force-stopped the application. With a remembered
  session, the first restart reclaimed the Room claim immediately but WorkManager delayed the next attempt by
  30 seconds. After the scheduler change, the next run reached the fixture again 1.74 seconds after force-stop
  and relaunch. The retry used the identical note ID and body, following session rotation and access verification.
  This timing describes one run on an emulator.
- Repeated the interrupted note send with Keep me signed in unchecked. The process returned to Sign in.
  The fixture received neither a refresh nor another note until the same account signed back in. It then
  received the identical note ID and body and the queue cleared.
  Real process death while the system picker is open remains a device check.
- The web run passed 201 Vitest cases and 10 phone-width Playwright scenarios. The production build
  passed with a warning for the 856.03 kB initial bundle against the 750 kB warning budget.

## Remaining device checks

Repeat the camera, location and picker checks on physical hardware. The emulator force-stop covers a note in
flight with both sign-in modes and a separate shift change after sign-out. Test the other preparation, rename,
claim, send and cleanup boundaries with remembered and memory-only sessions on hardware. Exercise
signed storage on a configured staging domain before distribution.
