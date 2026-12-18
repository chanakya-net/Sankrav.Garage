#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../src/mobile/android"
web=${GARAGE_HOSTNAME:-}
if [[ -z "$web" && -s dev-host.local ]]; then web="$(cat dev-host.local)"; fi
if [[ -z "$web" ]]; then
  domain="$(az containerapp env show -g intellibill-close-ring1 -n intelibill-dev-env --query properties.defaultDomain -o tsv)"
  [[ "$domain" == *.azurecontainerapps.io ]]
  web="sankrav-garage-dev-web.$domain"
  printf '%s\n' "$web" >dev-host.local
fi
photos="${PHOTO_STORAGE_ACCOUNT:-sankravgaragedevphotos}.blob.core.windows.net"
[[ "$web" != 127.0.0.1 && "$web" != 10.0.2.2 ]]
./gradlew :app:assembleDevelopmentDebug "-Pdevelopment.garageHost=$web" "-Pdevelopment.photoHost=$photos"
apk=app/build/outputs/apk/development/debug/app-development-debug.apk
"$ANDROID_HOME/build-tools/37.0.0/apksigner" verify "$apk"
out=../../../artifacts/mobile
mkdir -p "$out"
python3 - "$apk" "$web" "$photos" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as apk:
    dex = [apk.read(n) for n in apk.namelist() if n.endswith(".dex")]
    for expected in ("https://" + sys.argv[2] + "/api/", sys.argv[3]):
        if not any(expected.encode() + b"\0" in part for part in dex):
            sys.exit("Missing APK endpoint " + expected)
PY
cp "$apk" "$out/Sankrav-Garage-dev.apk"
printf 'Verified %s at https://%s/api/\n' "$out/Sankrav-Garage-dev.apk" "$web"
