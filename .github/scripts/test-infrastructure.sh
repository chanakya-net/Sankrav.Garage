#!/usr/bin/env bash
set -euo pipefail
# Needs no Azure access: the tests replace the providers with stand-ins.
cd "$(dirname "$0")/../../infra/azure"
tofu fmt -check -recursive
for root in common bootstrap envs/dev; do
  tofu -chdir="$root" init -backend=false -input=false -lockfile=readonly >/dev/null
  tofu -chdir="$root" validate
  tofu -chdir="$root" test
done
