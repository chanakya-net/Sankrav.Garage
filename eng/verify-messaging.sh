#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/messaging"

version=2.0.0-preview.1.local.1
packages=(MessageBridge.{Contracts,Publisher}."$version".nupkg)
# Reject extra packages in the source, including packages in NuGet's hierarchical layout.
diff -u <(printf './%s\n' "${packages[@]}") <(find . -iname '*.nupkg' | LC_ALL=C sort)
for package in "${packages[@]}"; do
  [[ -f "$package" && ! -L "$package" ]]
done
if command -v sha256sum >/dev/null; then
  sha256sum "${packages[@]}" | diff -u SHA256SUMS -
else
  shasum -a 256 "${packages[@]}" | diff -u SHA256SUMS -
fi
