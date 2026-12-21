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

The unsigned optimized production APK at the pre-SSO base `2a4f240` measured 8,057,956 bytes. The same
`:app:assembleProductionRelease` build after switching to AndroidX Browser 1.10.0 measured 8,024,731 bytes after review and ART profile regeneration.
The distribution verifier scans package contents for embedded Account host names, registration and secret
references and retired Garage sign-in routes.

Run `AccountReturnTest`, `StartupTest` and `FoldableTransitionTest` on a clean development install. These six tests
passed on an Android 16 Pixel 10 Pro Fold emulator. They use a simulated Garage server, the Android Keystore,
service reconstruction and simulated postures. Real verified HTTPS links, browser return after an OS kill,
silent sign-in and the manual return button still need the physical device checks in the mobile README.

The review build passed 427 JVM tests and the same six targeted emulator tests on a clean install. Both
`LaunchProfiles` journeys completed on a read-only Android 16 Pixel 10 Pro Fold emulator. Merging their
results produced 1,659 startup and 1,769 baseline rules. Both release packages passed the Android
distribution boundary scan and strict profile verification. The unsigned packages use reserved hosts.
