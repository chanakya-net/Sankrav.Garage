#!/usr/bin/env bash
# Ubuntu x64 GitHub runners only. Update the checksum and version together.
set -euo pipefail
version="$(cat "$(dirname "$0")/../.opentofu-version")"
[[ "$version" == 1.13.11 ]]
sha256=3bbd03884e96daa05e11c94ae3d785ba4506d945993c636868eb9b847e3298ba
target="$(mktemp -d "${RUNNER_TEMP:?}/tofu.XXXXXXXX")"
archive="tofu_${version}_linux_amd64.zip"
curl -fsSL --retry 3 --max-time 120 "https://github.com/opentofu/opentofu/releases/download/v$version/$archive" -o "$target/$archive"
printf '%s  %s\n' "$sha256" "$target/$archive" | sha256sum -c -
unzip -q "$target/$archive" tofu -d "$target"
printf '%s\n' "$target" >>"${GITHUB_PATH:?}"
