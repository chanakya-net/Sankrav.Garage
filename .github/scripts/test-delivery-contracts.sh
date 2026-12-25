#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
if ! command -v actionlint >/dev/null; then
  tools="$(mktemp -d)"
  trap 'rm -rf -- "$tools"' EXIT
  GOBIN="$tools" go install github.com/rhysd/actionlint/cmd/actionlint@v1.7.12
  export PATH="$tools:$PATH"
fi
actionlint
for script in .github/scripts/*.sh scripts/db/*.sh scripts/mobile/*.sh deploy/k3s/*.sh; do
  bash -n "$script"
done
for test_file in .github/scripts/tests/*.test.sh; do
  printf 'Testing %s\n' "$test_file"
  bash "$test_file"
done
python3 -m unittest discover -s scripts/ops
