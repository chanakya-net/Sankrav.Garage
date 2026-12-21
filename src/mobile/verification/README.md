# Android verification

Distribution, foldable transition, and baseline profile verification helpers for the Sankrav Garage Android client.

## Distribution checks

```sh
python3 -B src/mobile/verification/test_distribution.py
python3 -B src/mobile/verification/distribution.py production /path/to/signed.apk
```

Set `PRODUCTION_APPROVED_GARAGE_HOST` and `PRODUCTION_ANDROID_CERT_SHA256` (or `STAGING_` equivalents) before verifying a signed APK.

## Baseline profiles and macrobenchmarks

Refresh startup and interactive ART baseline profiles on a single connected Android device:

```sh
(cd src/mobile/android && ./gradlew :benchmark:recordGarageProfiles)
```

## Sankrav Account return checks

The unsigned optimized production APK measured 8,057,956 bytes at the pre-SSO base `2a4f240` and
8,045,099 bytes after guided Owner verification at `42a524f`. Both staging and production APKs passed
the identity boundary scan and strict profile verification. The unsigned packages use reserved hosts.

The final mobile checks at `42a524f` passed 444 JVM tests, including 17 guided Owner cases, and checked
241 production dependency licenses. The tests cover cancellation, replacing an abandoned browser attempt,
preserving the same creation key, matching the original account, and handling a new membership on return.

The Android 16 Pixel 10 Pro Fold emulator run at `d6e05fa` passed seven cases across
`AccountReturnTest`, `StartupTest` and `FoldableTransitionTest`. These use a simulated Garage server,
the Android Keystore, service reconstruction and simulated postures. Both `LaunchProfiles` journeys
completed and produced 1,668 startup and 1,775 baseline rules. The emulator run preceded the final
retry fixes. Verify HTTPS links, browser return after a real process kill, silent sign-in and the
manual return button on release-signed physical devices as described in the mobile README.
