#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
tofu fmt -recursive -check
for root in bootstrap envs/dev; do
  tofu -chdir="$root" init -backend=false -input=false -lockfile=readonly
  tofu -chdir="$root" validate
done
tofu -chdir=envs/dev test
