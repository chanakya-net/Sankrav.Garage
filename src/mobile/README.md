# Sankrav Garage mobile (Android)

Open [android](android) in Android Studio. The app talks to the Sankrav Garage API and supports compact phones,
unfolded tablets, and book/tabletop foldable postures. Read the [architecture guide](architecture_doc/architecture.md)
for foldable ownership, security, and static-analysis guardrails. See [verification](verification/README.md) for
distribution and baseline profile checks.

## Install the cloud dev APK

With JDK 21 and the Android SDK configured, run `bun run --cwd src android:dev` from the repository root. The script uses
`GARAGE_HOSTNAME`, then the ignored `src/mobile/android/dev-host.local`, then `garage.sankrav.com`. Android Studio
reads only the first two, so put the host name in that file to build the cloud app there. Set
`PHOTO_STORAGE_ACCOUNT` if using a different account. HTTPS requests go to the public proxy under `/api/`.

Install `artifacts/mobile/Sankrav-Garage-dev.apk` on Android 13 or newer. Cloud builds use `com.sankrav.garage.dev.cloud`
and local Docker builds use `com.sankrav.garage.dev`. Download the same artifact from an approved Dev release
or a manual Native mobile run on `main`. CI uses the fixed key in the
`DEV_APK_KEYSTORE` secret (a base64 `debug.keystore` with the standard Android debug passwords). Without it, keys
differ between runs and sign-in cannot return to the app. A signature
mismatch requires reinstalling the cloud app, which deletes its unsynced local data. Sync first.

## Run locally

Install Android Studio with the Android SDK and emulator. Android uses JDK 21, the checked-in Gradle wrapper, and the
[version catalog](android/gradle/libs.versions.toml). Never raise `minSdk` without explicit approval.

From the repository root, run the following setup once per checkout:

```sh
bun install --cwd src --frozen-lockfile
./src/node_modules/.bin/playwright install chromium
bun run --cwd src check:mobile
```

Set `ANDROID_HOME` and `JAVA_HOME` before running Gradle. Install the platform and build tools declared in
[the app configuration](android/app/build.gradle.kts). Select the `developmentDebug` variant and an API 33 or newer
emulator (or foldable AVD).

```sh
(cd src/mobile/android && ./gradlew :app:installDevelopmentDebug)
bun run --cwd src check:android
(cd src/mobile/android && ./gradlew :app:connectedDevelopmentDebugAndroidTest)
python3 scripts/quality/mobile/android/reports.py connected
```

For local SSO, run the HTTPS Garage and Sankrav Account stack described in the backend README. The emulator
and browser must resolve both local host names. Install the local development CA in the emulator user trust
store and use a browser that trusts that CA. Only development builds trust user certificates for
`garage.sankrav.test`. Loopback HTTP development builds can exercise local fixtures but cannot complete SSO.

```sh
cd src/mobile/android
./gradlew -Pdevelopment.garageHost=garage.sankrav.test :app:installDevelopmentDebug
./gradlew :app:signingReport
```

For emulator-only development, approve the test domain with
`adb shell pm set-app-links --package com.sankrav.garage.dev.cloud 2 garage.sankrav.test`. This bypasses the
domain association check and cannot establish that release links work. For a release build publish
`/.well-known/assetlinks.json` with the exact package ID and signing certificate SHA-256 fingerprint. Verify
`adb shell pm get-app-links <package>` reports the HTTPS host as verified without any manual override.

Set `staging.garageHost` or `production.garageHost` to the corresponding HTTPS DNS name in private Gradle
settings before packaging. Unconfigured hosts deliberately cannot connect. Release builds are unsigned until
distribution signing is supplied.

For signed photo previews, set `staging.photoHost` and `production.photoHost` to the exact storage DNS names in
private Gradle settings. A blank value disables remote previews. Development uses the Azurite endpoint under
`/devstoreaccount1/` on port 10010. `bun run android:local` also honours `GARAGE_AZURITE_BLOB_PORT`.

## Sign-in and intake

Tap **Continue with Sankrav Account** to open the system browser tab. The app receives a single-use Garage
return link. The Garage API alone uses the shared Sankrav Account registration, private receivers and five
service secrets. When an owner needs two-step verification, Garage opens Sankrav Account automatically.
Tap **Create workshop** once, follow the prompts to set up or use an authenticator, and save any recovery
codes shown. Garage submits the same workshop details on return. Cancelling keeps the details editable.
Choosing an Owner workshop also resumes automatically after verification. The refresh token is
kept in Android Keystore-backed storage, so the app stays signed in after a restart. Sign-out deletes it and
unfinished drafts, keeps unsent uploads for the same person, and makes the next sign-in ask for fresh authentication.
Sign out everywhere opens the account portal. During temporary service outages Garage keeps drafts and retries
session checks automatically.

New staff follow the email invitation in a browser, then choose to open the app. Garage routes the signed-in
person through workshop setup or selection as needed, then shows the shell with the active workshop, the person and their role, Sign out,
a switcher when there is more than one membership, and the Job book and Settings destinations. New job opens intake as
a full-screen task. After selecting the vehicle, tap Next on intake details, take or skip photos, and tap Next.
Enter the rough estimate in rupees and tap Open job. Documents offers Share intake receipt. Review the email,
language and photos before tapping Share. The customer needs the emailed code and the link shared through your
chosen app. The rough estimate does not change billing or approval totals. Preferences are reachable before sign-in.

The app claims only `/app-return/android` for completing an existing sign-in and `/app-open/android` for
opening Garage after joining on the web. Check both interactive and silent sign-in, closing the tab,
the manual return button, device rotation and an app process killed while the browser remains open.
Verify the fallback page with Garage uninstalled. Repeat on two physical Android versions and device makes.

For local visual review only, `-Pdevelopment.allowScreenshots=true` lets `developmentDebug` builds take screenshots.
Every other flavour and build type is compiled with `FLAG_SECURE` regardless of the property.

## Stage 2 evidence, work and handover

- **Photos** supports guided intake, individual CameraX shots and gallery selection. Location is optional. Gallery
  images without trustworthy capture time or embedded GPS keep no location. To see an uploaded photo's evidence,
  open the photo and select Photo details. CameraX and Checker Framework notices are in Settings → Library licenses.
- **Notes** and **Photos** can queue while disconnected on an editable job. After delivery or cancellation,
  staff may add notes and view saved photos. New photo uploads and removal are blocked for all roles.
  Tap the strip below the workshop name to inspect progress, retry eligible failures or delete local copies.
  Blocked uploads require restored access and manual retry by the original member. A local network failure
  allows immediate manual retry. A server deadline shows a countdown before retry becomes available.
- **Work** uses live server permissions to display prices, manage favourites, add lines, record usage and corrections,
  create estimates and collect decisions. Only staff actions can retry unconfirmed work changes. The Work tab also
  saves completion summaries and delivers jobs. Work complete locks edits for every role. To change a bill,
  an Owner or Manager must reopen the job before staff can enter a new completion summary.
- Customers answer approval requests in the web page. Stage 3 adds documents, alerts and push.

See [Stage 2 verification](verification/stage-02.md) for the test scenarios and remaining device checks.

## Stage 3 documents, alerts and push

- **Documents** is the last job tab. Desk roles choose the receipt language and photos, preview the receipt and save
  a frozen version. A lost reply leaves a pending receipt that only an explicit retry resends, with the same key,
  revision, language and photo order. Each version can open or print its PDF, and the app checks again while a PDF is
  still being prepared. Share link emails the access code to the customer and hands the link to the share sheet or
  the clipboard. The app records a share only after a target was chosen. Links can be resent or revoked while live.
- **Alerts** lists approval answers, expired or locked requests and failed approval emails for the signed-in person.
  The navigation badge counts unread alerts. Opening an alert marks it read and opens the job's Work tab. Without
  working push the list refreshes every minute while the app is in the foreground.
- **Staff** appears only for Owners. It covers invitations, roles and removal, the ageing threshold, shared document
  link defaults, approval link lifetime and hidden prices, and workshop favourites.

Push is optional per flavour. Set all four values in private Gradle settings, or none:

```properties
staging.firebase.appId=1:<sender>:android:<app>
staging.firebase.apiKey=<web API key from the Firebase Android app>
staging.firebase.projectId=<project id>
staging.firebase.senderId=<sender>
```

The build fails when only some are set. Without them the app never contacts Firebase and Alerts keeps polling.
There is no `google-services.json` and no Google Services plugin. The server needs `GARAGE_FIREBASE_PROJECT_ID` and
`GARAGE_FIREBASE_SERVICE_ACCOUNT_JSON` (see the [backend README](../backend/sankrav-garage/README.md)). Push messages
carry only random binding and alert IDs; the app reads the alert from the API before it shows anything.
Firebase, Google Play services and Protocol Buffers notices are in Settings → Library licenses.

See [Stage 3 verification](verification/stage-03.md) for results and the checks that still need real hardware.

## Quality rules and static guardrails

`bun run --cwd src check:android` enforces every guardrail before passing:

- **Kotlin PSI analyzer** (`scripts/quality/mobile/android/InspectKotlin.java`): file limit (500 lines), line length
  (140 chars), function length (80 lines), parameter count (6), nesting depth (4), no network/DB I/O in views, no
  cross-feature imports, no `Log`/`println` calls, no hardcoded theme colors/dimensions/fonts outside `theme/`, no
  unlocalized UI strings, and strict suppression rules (`// mobile-ignore <rule> -- <reason>` only).
- **Formatting & static analysis**: `ktlint`, `detekt` (0 issues, warnings as errors), Kotlin `allWarningsAsErrors`,
  and Android Lint (`warningsAsErrors = true`, `abortOnError = true`) across all variants, including negative tool
  verification on temporary failing fixtures. A newer version of a library or of the Gradle plugin is only listed in the
  Lint reports, because it would otherwise fail a build in which nothing changed.
- **Supply chain & release packaging**: Gradle dependency locking (`lockAllConfigurations()`), third-party license
  verification (`licences.py`), R8 minification + resource shrinking, backup/cleartext exclusion verification, and
  strict `profgen` baseline profile verification (`reports.py`).

## Distribution checks

Unsigned CI builds keep reserved `.invalid` endpoints. Before building a release bundle or using injected signing, set
`PRODUCTION_APPROVED_GARAGE_HOST` or `STAGING_APPROVED_GARAGE_HOST` (DNS name only, no scheme/port/path). Before
uploading a signed APK, verify its package ID, signing certificate SHA-256, and endpoint:

```sh
python3 -B src/mobile/verification/test_distribution.py
python3 -B src/mobile/verification/distribution.py production /path/to/signed.apk
```

## Regenerate assets

Run `bun scripts/quality/mobile-assets.mjs` after editing the web design tokens
([tokens.css](../frontend/shared/ui/styles/tokens.css)), palette definitions
([ib-theme.service.ts](../frontend/shared/ui/src/theme/ib-theme.service.ts)), mapped web strings, or native
translations. After replacing the Garage icon kit ([icons](../frontend/sankrav-garage/public/icons/)), run
`bun scripts/quality/mobile-assets.mjs --icons` and review the generated adaptive launcher layers and
[brand-digests.json](brand-digests.json). Run `bun run --cwd src check:mobile` to detect stale resources. Never edit generated
files directly.

The bundled variable typefaces are the upstream Google Fonts releases of Plus Jakarta Sans and IBM Plex Sans, verified
by SHA-256 with the [OFL attribution](../frontend/shared/ui/fonts/LICENSE) bundled in `res/raw/font_license.txt`.
