#!/usr/bin/env bash
set -euo pipefail

backend=false web=false mobile=false
if [[ ${1:-} == --all ]]; then
  backend=true web=true mobile=true
else
  while IFS= read -r file; do
    case "$file" in
      *.md) continue ;;
      .github/scripts/*|.github/workflows/build.yml|.github/workflows/deploy-dev.yml|.dockerignore|docker-compose.yml|docker-compose.identity.yml|scripts/identity/*)
        backend=true web=true ;;
      src/backend/*|tests/backend/*|scripts/db/*|eng/*|NuGet.Config|global.json|Directory.*|.editorconfig|Sankrav.Garage.slnx|scripts/quality/SourceSizeAnalyzer.cs)
        backend=true ;;
      src/frontend/*|tests/frontend/*|package.json|bun.lock|eslint.config.mjs|stylelint.config.mjs)
        web=true ;;
    esac
    case "$file" in
      .github/workflows/mobile.yml|.github/scripts/*|.gitignore|*/.gitignore|scripts/quality/mobile*|scripts/mobile/*|src/mobile/*|src/backend/*|src/frontend/shared/*|src/frontend/sankrav-garage/public/*|tests/contracts/*|package.json|bun.lock)
        mobile=true ;;
    esac
  done
fi
images="$(jq -cn --argjson backend "$backend" --argjson web "$web" '
  [if $backend then
    {name:"api",dockerfile:"src/backend/sankrav-garage/Dockerfile"},
    {name:"migrate",dockerfile:"src/backend/sankrav-garage/Dockerfile.migrate"}
  else empty end,
  if $web then {name:"web",dockerfile:"src/frontend/sankrav-garage/Dockerfile"} else empty end]
  | map(. + {tag:("garage-" + .name)})')"
printf 'garage_backend=%s\ngarage_web=%s\nimages=%s\nrelease_images=%s\n' "$backend" "$web" "$images" "$images"
printf 'mobile_checks=%s\nmobile_android=%s\n' "$mobile" "$mobile"
