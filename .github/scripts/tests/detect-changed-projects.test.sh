#!/usr/bin/env bash
set -euo pipefail
detect=.github/scripts/detect-changed-projects.sh
check() {
  local output
  output="$(printf '%s\n' "$1" | "$detect")"
  grep -qx "garage_backend=$2" <<<"$output"
  grep -qx "garage_web=$3" <<<"$output"
  grep -qx "mobile_checks=$4" <<<"$output"
  grep -qx "mobile_android=$4" <<<"$output"
  sed -n "s/^images=//p" <<<"$output" |
    jq -e --arg names "$5" 'map(.name) | join(",") == $names' >/dev/null
}
check src/backend/sankrav-garage/New.cs true false true api,migrate
check eng/identity/SHA256SUMS true false false api,migrate
check eng/messaging/SHA256SUMS true false false api,migrate
check scripts/db/new.sql true false false api,migrate
check src/frontend/shared/ui/fonts/new.ttf false true true web
check src/frontend/tests/e2e/new.ts false true false web
check src/contracts/money-v1.json true true true api,migrate,web
check src/.editorconfig true true true api,migrate,web
check src/mobile/android/test.kt false false true ''
check models/damage/damage-fp16.tflite false false true ''
check src/mobile/README.md false false false ''
check infra/azure/envs/dev/new.tf false false false ''
check .github/scripts/new.sh true true true api,migrate,web
"$detect" --all | sed -n 's/^images=//p' | jq -r '.[].dockerfile' | while read -r file; do test -f "$file"; done
