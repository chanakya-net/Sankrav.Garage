#!/bin/bash
# Changes Garage's apps on the cluster. release-k3s.yml runs it after approval.
#   release    Updates the database, then puts the API and the web app of one build on the cluster.
#   roll-back  Puts back the images and settings from before the last release. The database stays as it is.
#   start      Starts the version that ran last, after a stop.
#   stop-all   Removes both apps and waits until they are gone.
# If an app does not start, the versions that ran before come back, and an app that did not run before is removed again.
set -euo pipefail
cd "$(dirname "$0")"
# shellcheck source=SCRIPTDIR/release-lib.sh
source release-lib.sh

namespace=garage
all_apps=(api web)
# shellcheck disable=SC2016 # envsubst needs the names, not the values.
settings='$AZURE_TENANT_ID $API_IMAGE $WEB_IMAGE'

# Asks the cluster's own address, so a DNS problem does not undo a release. The second page needs the API, its database and its login
# keys. The last two are where Identity sends its messages.
answers() {
  local address=${API_URL#https://} page
  local ask=(curl -sSf --retry 5 --retry-all-errors --max-time 15 --output /dev/null)
  for page in / /api/identity/bootstrap; do
    "${ask[@]}" --resolve "garage.sankrav.com:443:${address%:*}" "https://garage.sankrav.com$page" || return 1
  done
  for page in events backchannel-logout; do
    "${ask[@]}" --head --resolve "garage-receiver.sankrav.com:443:${address%:*}" \
      "https://garage-receiver.sankrav.com/internal/identity/$page" || return 1
  done
}

case ${1:-} in
  release | roll-back | start)
    : "${AZURE_TENANT_ID:?}" "${API_URL:?}"
    dir=$(mktemp -d)
    trap 'rm -rf "$dir"' EXIT
    case $1 in
      release) release ;;
      roll-back) roll_back ;;
      start) start ;;
    esac
    ;;
  stop-all) stop web api ;;
  *)
    echo "Use: release.sh release | roll-back | start | stop-all" >&2
    exit 1
    ;;
esac
