#!/usr/bin/env bash
# Gitleaks runs on Linux CI, redacts findings and scans every new commit.
set -euo pipefail

directory="$(mktemp -d)"
trap 'rm -rf "$directory"' EXIT
archive="$directory/gitleaks.tar.gz"
url='https://github.com/gitleaks/gitleaks/releases/download/v8.30.1/gitleaks_8.30.1_linux_x64.tar.gz'
curl --fail --silent --show-error --location --retry 3 --output "$archive" "$url"
printf '%s  %s\n' '551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb' "$archive" | sha256sum -c -
tar -xzf "$archive" -C "$directory" gitleaks

mkdir "$directory/invalid"
dummy="$(printf 'example dummy placeholder for mobile' | sha256sum | cut -c1-36)"
printf 'token = "ghp_%s"\n' "$dummy" >"$directory/invalid/example.txt"
status=0
"$directory/gitleaks" dir --redact --no-banner --log-level error --exit-code 22 \
  --report-format json --report-path "$directory/report.json" "$directory/invalid" || status=$?
test "$status" = 22
jq -e 'any(.[]; .RuleID == "github-pat")' "$directory/report.json" >/dev/null

if [[ -n "${BASE_SHA:-}" ]]; then
  "$directory/gitleaks" git --redact --log-opts="$BASE_SHA..HEAD" .
else
  "$directory/gitleaks" dir --redact src/mobile
  "$directory/gitleaks" dir --redact scripts/quality/mobile
fi
