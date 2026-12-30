# Sankrav Garage mobile (Android)

Open [android](android) in Android Studio. The app talks to the Sankrav Garage API and supports compact phones,
unfolded tablets, and book/tabletop foldable postures. Read the [architecture guide](architecture_doc/architecture.md)
for foldable ownership, security and recovery. See [verification](verification/README.md) for
distribution and baseline profile checks.

## Install the cloud dev APK

With JDK 21 and the Android SDK configured, run `bun run --cwd src android:dev` from the repository root. The script uses
`GARAGE_HOSTNAME`, then the ignored `src/mobile/android/dev-host.local`, then `garage.sankrav.com`. Android Studio
reads only the first two, so put the host name in that file to build the cloud app there. Set
`PHOTO_STORAGE_ACCOUNT` if using a different account. HTTPS requests go to the public proxy under `/api/`.

Install `artifacts/mobile/Sankrav-Garage-dev.apk` on Android 13 or newer. Cloud builds use `com.sankrav.garage.dev.cloud`
and local Docker builds use `com.sankrav.garage.dev`. Download the same artifact from an approved Dev release
or a manual Native mobile run on `main`. CI uses the fixed key in the
`DEV_APK_KEYSTORE` secret (a base64 `debug.keystore` with the standard Android debug passwords). Its
SHA-256 fingerprint must match `ANDROID_CERT_SHA256` in `deploy/k3s/web.yaml`, or sign-in cannot return to the app. The
CI build stops if the secret is missing or the two differ. APKs built on your computer use your own debug key. A signature
mismatch requires reinstalling the cloud app, which deletes its unsynced local data. Sync first.

## Damage check

The app marks damage in photos of the Damage and Outside categories on the phone itself. The model is
[models/damage/damage-fp16.tflite](../../models/damage/damage-fp16.tflite) (59 MB). Every build packages the whole
`models` folder, so keep nothing else in it. This repository is public: never add customer or training photos.

After replacing the model, keep the limits in `DamageDetector.kt` in step with the accuracy tests and update
`damage-licenses.txt` if its sources change. `DamageDetectorTest` times it on a connected phone with photos that you copy
there, never into a build: `adb push damage-photos /sdcard/Android/data/<application ID>/files/`. The ID is
`com.sankrav.garage.dev` with a local server, `com.sankrav.garage.dev.cloud` with the cloud server and
`com.sankrav.garage.dev.cloud.trial` for Garage Trial. Without photos the test is skipped and names the folder it read.

`-Pdevelopment.trial=true` builds a second app, Garage Trial, that installs beside the cloud app and its unsynced data.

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

For local SSO, run the HTTPS Garage and Sankrav Account stack described in [the local account guide](../backend/sankrav-garage/identity/garage-account-local.md). The emulator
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

Use the [design requirements](SPEC.md) for access, recovery and acceptance criteria. Exercise Owner MFA
during workshop creation and selection. Cancel and confirm that input survives. Complete verification and
check that the app resumes once for the original person. Check that an invitation opens in the browser.

The app claims only `/app-return/android` for completing an existing sign-in and `/app-open/android` for
opening Garage after joining on the web. Check both interactive and silent sign-in, closing the tab,
the manual return button, device rotation and an app process killed while the browser remains open.
Verify the fallback page with Garage uninstalled. Repeat on two physical Android versions and device makes.

For local visual review only, `-Pdevelopment.allowScreenshots=true` lets `developmentDebug` builds take screenshots.
Every other flavour and build type is compiled with `FLAG_SECURE` regardless of the property.

## Stage 2 evidence, work and handover

See [Stage 2 verification](verification/stage-02.md) for device scenarios and outstanding checks.

## Stage 3 documents, alerts and push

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

## Distribution checks

Unsigned CI builds keep reserved `.invalid` endpoints. Before building a release bundle or using injected signing, set
`PRODUCTION_APPROVED_GARAGE_HOST` or `STAGING_APPROVED_GARAGE_HOST` (DNS name only, no scheme/port/path). Before
uploading a signed APK, set the matching certificate fingerprint as described in [distribution checks](verification/README.md#distribution-checks).
Verify its package ID, signing certificate and endpoint.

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
