# Sankrav Garage mobile (Android)

Open [android](android) in Android Studio. The app talks to the Sankrav Garage API and supports compact phones,
unfolded tablets, and book/tabletop foldable postures. Read the [architecture guide](architecture_doc/architecture.md)
for foldable ownership, security, and static-analysis guardrails. See [verification](verification/README.md) for
distribution and baseline profile checks.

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

On Android 16 and earlier emulators, a plain `development` build reaches the host Garage API at
`http://10.0.2.2:8080/api/` with no port forwarding. Android 17 blocks apps from that address. There, and on USB devices,
pass `-Pdevelopment.garageHost=127.0.0.1` and forward the port with `adb reverse tcp:8080 tcp:8080` before launching. Override the port with `-Pdevelopment.garagePort=<port>` for a separate
stack. Set `staging.garageHost` or `production.garageHost` to the corresponding HTTPS DNS name in private Gradle
settings before packaging. Unconfigured hosts deliberately cannot connect. Release builds are unsigned until
distribution signing is supplied.

## Stage 1: what the app does today

Sign in, owner registration with email verification, password reset and workshop invitations (App Link or pasted
link) lead to workshop setup or selection, then the shell: the active workshop, the person and their role, Sign out,
a switcher when there is more than one membership, and the Job book and Settings destinations. New job opens intake as
a full-screen task; a confirmed intake opens the job. Preferences are reachable before sign-in.

Invitation links verify as Android App Links only for the configured HTTPS `garageHost` of each flavour
(`https://<host>/accept-invitation?token=…`); unconfigured builds use a reserved `.invalid` host. Publish
`/.well-known/assetlinks.json` for the package and signing certificate on each host. The development flavour also
accepts the local web link `http://localhost:4100/accept-invitation?token=…` and a bare token when pasted.

For local visual review only, `-Pdevelopment.allowScreenshots=true` lets `developmentDebug` builds take screenshots.
Every other flavour and build type is compiled with `FLAG_SECURE` regardless of the property.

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
