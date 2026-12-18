#!/usr/bin/env bash
set -euo pipefail

# Resolves the latest verified image digest for each ticked app from successful
# main Build runs, allowing unchanged stacks to come from earlier Build runs.
output_file="${1:?Expected output JSON path}"
shift
(($# > 0)) || {
  printf 'Select at least one app.\n' >&2
  exit 1
}

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
manifest="$script_dir/dev-release-manifest.sh"
repo="${GITHUB_REPOSITORY:?Expected GITHUB_REPOSITORY}"
max_pages="${MAX_RUN_PAGES:-5}"

jq -en --args '
  def known: ["garage-api","garage-web"];
  $ARGS.positional as $apps
  | all($apps[]; . as $app | known | index($app) != null)
    and ($apps | length) == ($apps | unique | length)
' -- "$@" >/dev/null || {
  printf 'Unknown or duplicate app name.\n' >&2
  exit 1
}

file_sha256() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

remaining=("$@")
images='{}'
sources='{}'

for ((page = 1; page <= max_pages && ${#remaining[@]} > 0; page++)); do
  gh api "repos/$repo/actions/workflows/build.yml/runs?branch=main&status=success&per_page=100&page=$page" >"$work/page.json"
  run_count="$(jq -r '.workflow_runs | length' "$work/page.json")"
  ((run_count > 0)) || break

  while IFS= read -r run_json; do
    ((${#remaining[@]} > 0)) || break
    printf '%s\n' "$run_json" >"$work/run.json"

    run_id="$(jq -r '.id // empty' "$work/run.json")"
    run_sha="$(jq -r '.head_sha // empty' "$work/run.json")"
    if [[ -z "$run_id" || "$run_id" == "${GITHUB_RUN_ID:-}" ]]; then
      continue
    fi
    if ! attempt="$(bash "$manifest" verify-run "$work/run.json" 2>/dev/null)"; then
      continue
    fi

    # A combined release needs one complete artifact for this exact main commit.
    if [[ "${REQUIRE_DISPATCH_COMMIT:-false}" == true && "$run_sha" != "${GITHUB_SHA:?}" ]]; then
      continue
    fi

    artifact_name="dev-release-$attempt"
    gh api "repos/$repo/actions/runs/$run_id/artifacts?name=$artifact_name" >"$work/artifacts.json"
    artifact="$(jq -c --arg name "$artifact_name" '
      [.artifacts[]? | select(.name == $name and .expired == false)]
      | sort_by(.created_at)
      | last // empty
    ' "$work/artifacts.json")"
    [[ -n "$artifact" ]] || continue

    artifact_id="$(jq -r '.id' <<<"$artifact")"
    expected_digest="$(jq -r '.digest // empty' <<<"$artifact")"
    gh api "repos/$repo/actions/artifacts/$artifact_id/zip" >"$work/artifact.zip"
    if [[ ! "$expected_digest" =~ ^sha256:[a-f0-9]{64}$ ]]; then
      echo "Missing artifact digest" >&2
      exit 1
    else
      actual_digest="sha256:$(file_sha256 "$work/artifact.zip")"
      if [[ "$actual_digest" != "$expected_digest" ]]; then
        printf 'Artifact digest mismatch for Build run %s (%s).\n' "$run_id" "$artifact_name" >&2
        exit 1
      fi
    fi

    unzip -p "$work/artifact.zip" dev-release.json >"$work/dev-release.json"
    result="$(PUBLISH_COMMIT="$run_sha" bash "$manifest" available "$work/dev-release.json" "$attempt" "${remaining[@]}")"

    matched_count="$(jq -r '.matched_apps | length' <<<"$result")"
    ((matched_count > 0)) || continue
    if [[ "${REQUIRE_DISPATCH_COMMIT:-false}" == true && "$matched_count" != "$#" ]]; then
      continue
    fi

    added_images="$(jq -c '.images' <<<"$result")"
    images="$(jq -cn --argjson current "$images" --argjson added "$added_images" '$current + $added')"
    sources="$(jq -cn \
      --argjson current "$sources" \
      --argjson added "$added_images" \
      --arg run_id "$run_id" \
      --arg commit "$run_sha" '
        $current + ($added | with_entries(.value = {image: .value, run_id: $run_id, commit: $commit}))
      ')"

    next_remaining=()
    for app in "${remaining[@]}"; do
      if ! jq -e --arg app "$app" '.matched_apps | index($app) != null' <<<"$result" >/dev/null; then
        next_remaining+=("$app")
      fi
    done
    remaining=("${next_remaining[@]+"${next_remaining[@]}"}")
  done < <(jq -c '.workflow_runs[]' "$work/page.json")
done

if ((${#remaining[@]} > 0)); then
  if [[ "${REQUIRE_DISPATCH_COMMIT:-false}" == true ]]; then
    echo "Wait for the full main Build for this commit or run Build manually on main. No deployment started." >&2
    exit 1
  fi
  printf 'No verified main Build manifest contains images for: %s. Run Build manually on main to publish them.\n' \
    "${remaining[*]}" >&2
  exit 1
fi

jq -cn --argjson images "$images" --argjson sources "$sources" '{images: $images, sources: $sources}' >"$output_file"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  printf 'images=%s\n' "$images" >>"$GITHUB_OUTPUT"
fi
