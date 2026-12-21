#!/usr/bin/env bash
set -euo pipefail

backend=false web=false mobile=false
if [[ ${1:-} == --all ]]; then
  backend=true web=true mobile=true
else
  while IFS= read -r file; do
    case "$file" in
      *.md) continue ;;
      .github/scripts/*|.github/workflows/build.yml|.github/workflows/deploy-dev.yml|.dockerignore|src/backend/docker-compose.yml|src/backend/docker-compose.identity.yml|scripts/identity/*|src/contracts/*|src/.editorconfig)
        backend=true web=true ;;
      src/backend/*|src/backend/tests/*|scripts/db/*|eng/*|scripts/quality/SourceSizeAnalyzer.cs)
        backend=true ;;
      src/frontend/*|src/frontend/tests/*|src/package.json|src/bun.lock)
        web=true ;;
    esac
    case "$file" in
      .github/workflows/mobile.yml|.github/scripts/*|.gitignore|*/.gitignore|scripts/quality/mobile*|scripts/mobile/*|src/mobile/*|src/backend/*|src/frontend/shared/*|src/frontend/sankrav-garage/public/*|src/contracts/*|src/.editorconfig|src/package.json|src/bun.lock)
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
