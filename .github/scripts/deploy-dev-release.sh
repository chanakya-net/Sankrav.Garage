#!/usr/bin/env bash
set -euo pipefail
umask 077

group="${RESOURCE_GROUP:?Expected the Dev resource group}"
images="${IMAGES:?Expected the verified image digests}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
apps=(api web)
jq -e 'keys == ["api","migrate"] or keys == ["web"] or keys == ["api","migrate","web"]' <<<"$images" >/dev/null
image_for() {
  jq -r --arg name "$1" '.[$name] // empty' <<<"$images"
}

save_rollback_image() {
  local app="$1" revisions attempt max_attempts=60
  for ((attempt = 1; attempt <= max_attempts; attempt++)); do
    revisions="$(az containerapp revision list --resource-group "$group" --name "sankrav-garage-dev-$app" \
      --query '[?properties.active].properties.template.containers[0].image' -o json)" || return
    if jq -er 'select(type == "array" and length == 1) | .[0] | select(type == "string" and length > 0)' \
      <<<"$revisions" >"$work/$app.previous"; then
      return 0
    fi
    if ((attempt < max_attempts)); then
      sleep "${POLL_INTERVAL_SECONDS:-5}"
    fi
  done
  printf 'Could not capture a single active rollback image for sankrav-garage-dev-%s.\n' "$app" >&2
  return 1
}

update_app() {
  az containerapp update --resource-group "$group" --name "sankrav-garage-dev-$1" \
    --image "$2" --output none --only-show-errors
}

rollback_app() {
  local app="$1" previous
  [[ -f "$work/$app.touched" ]] || return 0
  previous="$(cat "$work/$app.previous")"
  printf 'Restoring %s to %s.\n' "$app" "$previous"
  if ! update_app "$app" "$previous" ||
    ! EXPECTED_API_IMAGE="$previous" "$script_dir/wait-for-container-app-revisions.sh" "$group" "sankrav-garage-dev-$app"; then
    printf 'Could not verify restoration of %s. Inspect the Dev revisions.\n' "$app" >&2
  fi
}

finish() {
  local status=$? index
  if ((status != 0)); then
    for ((index = ${#apps[@]} - 1; index >= 0; index--)); do
      rollback_app "${apps[index]}"
    done
  fi
  rm -rf -- "$work"
  exit "$status"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

migrate() {
  local service="$1" job="$2" image="$3" execution
  printf 'Running %s migrations and checking runtime grants.\n' "$service"
  az containerapp job show --resource-group "$group" --name "$job" --query properties.template -o json |
    jq -ec --arg image "$image" '
      select(.containers | length == 1 and .[0].name == "migrate")
      | .containers[0] += {
          image: $image, command: ["/app/apply-dev-migration.sh"], args: []
        }
    ' >"$work/job-template.json"
  execution="$(az containerapp job start --resource-group "$group" --name "$job" \
    --yaml "$work/job-template.json" --query name -o tsv)"
  [[ -n "$execution" ]]
  # The job timeout is 30 minutes. Allow another few minutes for startup and polling.
  MAX_POLLS=400 "$script_dir/wait-for-container-app-job.sh" "$group" "$job" "$execution"
  printf -- '- %s migration and grants: `%s`\n' "$service" "$execution" >>"$GITHUB_STEP_SUMMARY"
}

release_app() {
  local name="$1" image="$2"
  if [[ "$(cat "$work/$name.previous")" != "$image" ]]; then
    touch "$work/$name.touched"
    update_app "$name" "$image"
  fi
  EXPECTED_API_IMAGE="$image" "$script_dir/wait-for-container-app-revisions.sh" "$group" "sankrav-garage-dev-$name"
}

printf '## Dev application release\n\n' >>"${GITHUB_STEP_SUMMARY:?}"
for app in "${apps[@]}"; do
  if [[ -n "$(image_for "$app")" ]]; then
    save_rollback_image "$app"
  fi
done

if [[ -n "$(image_for migrate)" ]]; then
  migrate garage sankrav-garage-dev-migrate "$(image_for migrate)"
fi

for app in "${apps[@]}"; do
  image="$(image_for "$app")"
  if [[ -n "$image" ]]; then
    release_app "$app" "$image"
  fi
done

EXPECTED_API_IMAGE="$(image_for api)" EXPECTED_WEB_IMAGE="$(image_for web)" \
  "$script_dir/wait-for-container-app-revisions.sh" "$group" "sankrav-garage-dev-api" "sankrav-garage-dev-web"
bash "$script_dir/../../.tofu/scripts/check-garage-hostname.sh" "$group" "${GARAGE_HOSTNAME:-}"
jq -r 'to_entries[] | "- " + .key + ": `" + .value + "`"' <<<"$images" >>"$GITHUB_STEP_SUMMARY"
