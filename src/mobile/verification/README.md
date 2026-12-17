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
