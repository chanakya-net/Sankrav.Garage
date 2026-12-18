#!/usr/bin/env bash
set -euo pipefail

# Verifies that the Dev environment requires reviewer approval and writes the
# resolved Build provenance table before GitHub pauses for Dev approval.
resolved_file="${1:?Expected resolved release JSON path}"
repo_url="${GITHUB_SERVER_URL:?}/${GITHUB_REPOSITORY:?}"
dispatch_sha="${GITHUB_SHA:?}"

# GitHub pauses the dev job only when the environment has a required reviewer.
if ! gh api "repos/$GITHUB_REPOSITORY/environments/dev" |
  jq -e 'any(.protection_rules[]?; .type == "required_reviewers" and (.reviewers | length > 0))' >/dev/null; then
  echo 'Configure a required reviewer on the dev environment before deploying to Dev.' >&2
  exit 1
fi

{
  printf '## Digests awaiting Dev deployment\n\n'
  printf 'Selected apps: %s\n\n' "${RELEASE_APPS:?}"
  printf 'Dispatch commit: `%s`\n\n' "$dispatch_sha"
  printf '| Image | Build | Commit | Digest |\n'
  printf '| --- | --- | --- | --- |\n'
  jq -r --arg repo_url "$repo_url" --arg dispatch_sha "$dispatch_sha" '
    .sources
    | to_entries
    | sort_by(.key)[]
    | .value as $src
    | ($src.commit[0:8]) as $short
    | (if $src.commit == $dispatch_sha then "`" + $short + "`"
       else "`" + $short + "` ([compare](" + $repo_url + "/compare/" + $src.commit + "..." + $dispatch_sha + "))"
       end) as $commit_cell
    | "| `" + .key + "` | [Build " + $src.run_id + "](" + $repo_url + "/actions/runs/" + $src.run_id + ") | "
      + $commit_cell + " | `" + $src.image + "` |"
  ' "$resolved_file"
  printf '\nIn **Review deployments**, approve **dev** to deploy these images, or reject to stop the release.\n'
} >>"${GITHUB_STEP_SUMMARY:?}"

different_builds="$(jq -r --arg dispatch_sha "$dispatch_sha" '
  [.sources[] | select(.commit != $dispatch_sha) | {run_id, commit}]
  | unique_by(.run_id)
  | map("Build " + .run_id + " (" + .commit[0:8] + ")")
  | join(", ")
' "$resolved_file")"

if [[ -n "$different_builds" ]]; then
  printf '::warning::Selected Dev images include %s (dispatch commit %s). Review the summary before approving Dev.\n' \
    "$different_builds" "${dispatch_sha:0:8}"
  printf 'name=Confirm Dev release (dispatch %s)\n' "${dispatch_sha:0:8}" >>"${GITHUB_OUTPUT:?}"
else
  printf 'name=Deploy apps to Dev\n' >>"${GITHUB_OUTPUT:?}"
fi
