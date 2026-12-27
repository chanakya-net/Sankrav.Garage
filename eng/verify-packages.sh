#!/usr/bin/env bash
# The Docker build stage has Bash and sha256sum. Never download packages there.
set -euo pipefail
cd "$(dirname "$0")"
props=../src/backend/Directory.Packages.props

verify() (
  local folder="$1" id version pin
  shift
  local -a files=()
  version=""
  for id in "$@"; do
    pin=$(grep -F "Include=\"$id\"" "$props" | sed -nE 's/.*Version="\[([0-9]+\.[0-9]+\.[0-9]+)\]".*/\1/p')
    [[ "$pin" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ && ( -z "$version" || "$pin" = "$version" ) ]]
    version=$pin
    files+=("$id.$version.nupkg")
  done
  [[ -d "$folder" && ! -L "$folder" ]]
  cd "$folder"
  shopt -s nullglob dotglob
  local -a entries=(*)
  (( ${#entries[@]} == ${#files[@]} + 1 )) || { echo "Run python3 eng/bootstrap-packages.py before building." >&2; exit 1; }
  for file in SHA256SUMS "${files[@]}"; do
    [[ -f "$file" && ! -L "$file" ]] || { echo 'Run python3 eng/bootstrap-packages.py before building.' >&2; exit 1; }
  done
  if command -v sha256sum >/dev/null; then
    sha256sum "${files[@]}" | diff -u SHA256SUMS -
  else
    shasum -a 256 "${files[@]}" | diff -u SHA256SUMS -
  fi
)
verify identity Sankrav.Identity.AspNetCore Sankrav.Identity.Client Sankrav.Identity.Contracts
verify messaging MessageBridge.Contracts MessageBridge.Publisher
