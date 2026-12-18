# Sankrav Garage mobile (Android)

Open [android](android) in Android Studio. The app talks to the Sankrav Garage API and supports compact phones,
unfolded tablets, and book/tabletop foldable postures. Read the [architecture guide](architecture_doc/architecture.md)
for foldable ownership, security, and static-analysis guardrails. See [verification](verification/README.md) for
distribution and baseline profile checks.

## Install the cloud dev APK

With JDK 21 and the Android SDK configured, run `bun run android:dev` from the repository root. The script uses
`GARAGE_HOSTNAME`, the ignored `src/mobile/android/dev-host.local`, or the Azure CLI to discover the shared
environment domain. The first successful discovery saves the public web host for Android Studio. Set
`PHOTO_STORAGE_ACCOUNT` if using a different account. HTTPS requests go to the public proxy under `/api/`.

Install `artifacts/mobile/Sankrav-Garage-dev.apk` on Android 13 or newer. Cloud builds use `com.sankrav.garage.dev.cloud`
and local Docker builds use `com.sankrav.garage.dev`. Download the same artifact from a configured main Build,
manual Native mobile run or a successful dev app deployment. CI debug keys can differ between runs. A signature
mismatch requires reinstalling the cloud app, which deletes its unsynced local data. Sync first.

## Run locally

Install Android Studio with the Android SDK and emulator. Android uses JDK 21, the checked-in Gradle wrapper, and the
[version catalog](android/gradle/libs.versions.toml). Never raise `minSdk` without explicit approval.

From the repository root, run the following setup once per checkout:

```sh
bun install --frozen-lockfile
bun x playwright install chromium
bun run check:mobile
```

Set `ANDROID_HOME` and `JAVA_HOME` before running Gradle. Install the platform and build tools declared in
[the app configuration](android/app/build.gradle.kts). Select the `developmentDebug` variant and an API 33 or newer
emulator (or foldable AVD).

```sh
(cd src/mobile/android && ./gradlew :app:installDevelopmentDebug)
bun run check:android
(cd src/mobile/android && ./gradlew :app:connectedDevelopmentDebugAndroidTest)
python3 scripts/quality/mobile/android/reports.py connected
```

To try the app against the local Docker API, start an emulator or connect a device and run `bun run android:local` from
the repository root. It builds, forwards the ports, installs and starts the app. Run it again after a device restart.

On Android 16 and earlier emulators, `-Pdevelopment.garageHost=10.0.2.2` reaches the host Garage API at
`http://10.0.2.2:8080/api/` with no port forwarding. Android 17 blocks apps from that address. There, and on USB devices,
pass `-Pdevelopment.garageHost=127.0.0.1` and forward the port with `adb reverse tcp:8080 tcp:8080` before launching. Override the port with `-Pdevelopment.garagePort=<port>` for a separate
stack. Set `staging.garageHost` or `production.garageHost` to the corresponding HTTPS DNS name in private Gradle
settings before packaging. Unconfigured hosts deliberately cannot connect. Release builds are unsigned until
distribution signing is supplied.

For signed photo previews, set `staging.photoHost` and `production.photoHost` to the exact storage DNS names in
private Gradle settings. A blank value disables remote previews. Development uses the Azurite endpoint under
`/devstoreaccount1/` on port 10010. `bun run android:local` also honours `GARAGE_AZURITE_BLOB_PORT`.

## Sign-in and intake

Sign in, owner registration with email verification, password reset and workshop invitations (App Link or pasted
link) lead to workshop setup or selection, then the shell: the active workshop, the person and their role, Sign out,
a switcher when there is more than one membership, and the Job book and Settings destinations. New job opens intake as
a full-screen task. After selecting the vehicle, tap Next on intake details, take or skip photos, and tap Next.
Enter the rough estimate in rupees and tap Open job. Documents offers Share intake receipt. Review the email,
language and photos before tapping Share. The customer needs the emailed code and the link shared through your
chosen app. The rough estimate does not change billing or approval totals. Preferences are reachable before sign-in.

Invitation links verify as Android App Links only for the configured HTTPS `garageHost` of each flavour
(`https://<host>/accept-invitation?token=…`); unconfigured builds use a reserved `.invalid` host. Publish
`/.well-known/assetlinks.json` for the package and signing certificate on each host. The development flavour also
accepts the local web link `http://localhost:4100/accept-invitation?token=…` and a bare token when pasted.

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

`bun run check:android` enforces every guardrail before passing:

- **Kotlin PSI analyzer** (`scripts/quality/mobile/android/InspectKotlin.java`): file limit (500 lines), line length
  (140 chars), function length (80 lines), parameter count (6), nesting depth (4), no network/DB I/O in views, no
  cross-feature imports, no `Log`/`println` calls, no hardcoded theme colors/dimensions/fonts outside `theme/`, no
  unlocalized UI strings, and strict suppression rules (`// mobile-ignore <rule> -- <reason>` only).
- **Formatting & static analysis**: `ktlint`, `detekt` (0 issues, warnings as errors), Kotlin `allWarningsAsErrors`,
  and Android Lint (`warningsAsErrors = true`, `abortOnError = true`) across all variants, including negative tool
  verification on temporary failing fixtures.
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
[brand-digests.json](brand-digests.json). Run `bun run check:mobile` to detect stale resources. Never edit generated
files directly.

The bundled variable typefaces are the upstream Google Fonts releases of Plus Jakarta Sans and IBM Plex Sans, verified
by SHA-256 with the [OFL attribution](../frontend/shared/ui/fonts/LICENSE) bundled in `res/raw/font_license.txt`.
