#!/usr/bin/env bash
set -euo pipefail

# select and available pick the images of the ticked apps. An API brings its
# migration image, so its migrations run before it starts.
mode="${1:?Expected write, verify-run, select, or available}"
file="${2:?Expected JSON path}"
image_prefix="ghcr.io/${GITHUB_REPOSITORY:?}/"
image_prefix="$(printf '%s' "$image_prefix" | tr '[:upper:]' '[:lower:]')"

manifest_jq_defs='
  def known_keys: [["api","migrate"], ["web"], ["api","migrate","web"]];
  def app_images: {"garage-api":["api","migrate"],"garage-web":["web"]};
  def validate_manifest($sha; $attempt; $prefix):
    select(.commit == $sha and .attempt == $attempt)
    | .images
    | select(type == "object" and (keys as $keys | any(known_keys[]; . == $keys)))
    | select(all(to_entries[]; .key as $key | .value
        | type == "string" and startswith($prefix + $key + "@")
          and (split("@") | length == 2 and (.[1] | test("^sha256:[a-f0-9]{64}$")))));
'

case "$mode" in
  write)
    jq -es --arg sha "${GITHUB_SHA:?}" --arg attempt "${GITHUB_RUN_ATTEMPT:?}" '
      {commit: $sha, attempt: $attempt, images: (add // {})}
    ' "${@:3}" >"$file"
    jq -e --arg sha "$GITHUB_SHA" --arg attempt "$GITHUB_RUN_ATTEMPT" --arg prefix "$image_prefix" "
      ${manifest_jq_defs}
      validate_manifest(\$sha; \$attempt; \$prefix)
    " "$file" >/dev/null
    ;;
  verify-run)
    jq -er --arg repo "$GITHUB_REPOSITORY" '
      select(.head_repository.full_name == $repo and .repository.full_name == $repo
        and (.head_sha | test("^([0-9a-f]{40}|[0-9a-f]{64})$")) and .head_branch == "main"
        and (.path == ".github/workflows/build.yml" or .path == ".github/workflows/build.yml@main")
        and (.event == "push" or .event == "workflow_dispatch")
        and .status == "completed" and .conclusion == "success"
        and (.run_attempt | type == "number"))
      | .run_attempt
    ' "$file" || {
      printf 'Use a successful Build run from main in this repository.\n' >&2
      exit 1
    }
    ;;
  select)
    attempt="${3:?Expected publish attempt}"
    (($# > 3)) || {
      printf 'Select at least one app.\n' >&2
      exit 1
    }
    apps="$(printf '%s\n' "${@:4}" | jq -Rsc 'split("\n") | map(select(length > 0))')"
    jq -ec --arg sha "${PUBLISH_COMMIT:-${GITHUB_SHA:?}}" --arg attempt "$attempt" --argjson apps "$apps" --arg prefix "$image_prefix" "
      ${manifest_jq_defs}
      select(all(\$apps[]; app_images[.] != null) and (\$apps | length) == (\$apps | unique | length))
      | ([\$apps[] | app_images[.][]]) as \$wanted
      | validate_manifest(\$sha; \$attempt; \$prefix)
      | with_entries(select(.key as \$key | \$wanted | index(\$key) != null))
      | select(length == (\$wanted | length))
    " "$file" || {
      printf 'The Build run lacks a ticked app, the app name is unknown, or an image digest is invalid.\n' >&2
      exit 1
    }
    ;;
  available)
    attempt="${3:?Expected publish attempt}"
    (($# > 3)) || {
      printf 'Select at least one app.\n' >&2
      exit 1
    }
    apps="$(printf '%s\n' "${@:4}" | jq -Rsc 'split("\n") | map(select(length > 0))')"
    jq -ec --arg sha "${PUBLISH_COMMIT:-${GITHUB_SHA:?}}" --arg attempt "$attempt" --argjson apps "$apps" --arg prefix "$image_prefix" "
      ${manifest_jq_defs}
      select(all(\$apps[]; app_images[.] != null) and (\$apps | length) == (\$apps | unique | length))
      | validate_manifest(\$sha; \$attempt; \$prefix) as \$images
      | [\$apps[] | select(. as \$app | all(app_images[\$app][]; \$images[.] != null))] as \$matched
      | ([\$matched[] | app_images[.][]] | unique) as \$wanted
      | {
          matched_apps: \$matched,
          images: (\$images | with_entries(select(.key as \$key | \$wanted | index(\$key) != null)))
        }
    " "$file" || {
      printf 'The Build manifest is invalid or an app name is unknown.\n' >&2
      exit 1
    }
    ;;
  *)
    printf 'Unsupported manifest operation: %s\n' "$mode" >&2
    exit 1
    ;;
esac
