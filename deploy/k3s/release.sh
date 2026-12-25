#!/bin/bash
# Changes Garage's apps on the cluster. release-k3s.yml runs it after approval. It never touches the database.
#   release   Puts the API and the web app of one commit on the cluster.
#   stop-all  Removes both apps and waits until they are gone.
# If an app does not start, the versions that ran before come back, and an app that did not run before is removed again.
# Same way of working as deploy/k3s/release.sh in Sankrav.Identity.
set -euo pipefail
cd "$(dirname "$0")"

kube() {
  kubectl --namespace garage "$@"
}

confirm_migration() {
  local migrated
  migrated=$(kube get namespace garage --output json | jq -r '.metadata.annotations["platform.sankrav.com/migrated"] // empty')
  # An older commit is fine too: its migrations are part of the newer one. That is how an earlier version is put back.
  if [[ -z $migrated ]] || ! git merge-base --is-ancestor "$COMMIT" "$migrated"; then
    echo "The migration of $COMMIT has not succeeded. Run it first with Deploy Platform Dev in Sankrav.Identity. Nothing was changed." >&2
    return 1
  fi
}

image_of() {
  jq -er --arg app "$1" '.[$app]' <<< "$IMAGES"
}

revision() {
  kube get deployment "$1" --ignore-not-found --output 'jsonpath={.metadata.annotations.deployment\.kubernetes\.io/revision}'
}

remove() {
  local app=$1 left
  kube delete deployment "$app" --ignore-not-found --cascade=foreground --timeout=3m &&
    kube wait pod --selector "platform.sankrav.com/app=$app" --for=delete --timeout=3m &&
    left=$(kube get pods --selector "platform.sankrav.com/app=$app" --output name) &&
    [[ -z $left ]]
}

stop() {
  local app
  for app in "$@"; do
    if ! remove "$app"; then
      echo "$app may still run. Look at its pods." >&2
      return 1
    fi
    echo "$app is gone."
  done
}

put_back() {
  local app incomplete=""
  for app in "$@"; do
    if [[ -z ${before[$app]} ]]; then
      remove "$app" || incomplete+=" $app"
    elif [[ $(revision "$app") != "${before[$app]}" ]]; then
      kube rollout undo "deployment/$app" --to-revision="${before[$app]}" &&
        kube rollout status "deployment/$app" --timeout=5m || incomplete+=" $app"
    fi
  done
  if [[ -n $incomplete ]]; then
    echo "Not put back:$incomplete. Look at their pods." >&2
  fi
}

# DNS may still lead to the old hosting, so this asks the cluster's own address. The second page needs the API, its database and its
# login keys. The last two are where Identity sends its messages.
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

release() {
  local app failed="" image
  local apps=(api web)
  declare -gA before
  confirm_migration
  for app in "${apps[@]}"; do
    image=$(image_of "$app")
    export "${app^^}_IMAGE=$image"
    # shellcheck disable=SC2016 # envsubst needs the names, not the values.
    envsubst '$AZURE_TENANT_ID $API_IMAGE $WEB_IMAGE' < "$app.yaml" > "$dir/$app.yaml"
    before[$app]=$(revision "$app")
  done

  # "kubectl rollout undo" leaves its own mark on what it put back, so a release has to claim these settings again.
  kube apply --server-side --force-conflicts --field-manager=release --filename "$dir" || failed="The cluster refused the new version."
  for app in "${apps[@]}"; do
    [[ -n $failed ]] || kube rollout status "deployment/$app" --timeout=6m || failed="$app did not start."
  done
  [[ -n $failed ]] || answers || failed="Garage's pages do not answer."
  if [[ -n $failed ]]; then
    echo "$failed Going back to what ran before." >&2
    put_back "${apps[@]}"
    return 1
  fi
  echo "Now running the images of $COMMIT: ${apps[*]}"
}

case ${1:-} in
  release)
    : "${COMMIT:?}" "${IMAGES:?}" "${AZURE_TENANT_ID:?}" "${API_URL:?}"
    dir=$(mktemp -d)
    trap 'rm -rf "$dir"' EXIT
    release
    ;;
  stop-all) stop web api ;;
  *)
    echo "Use: release.sh release | stop-all" >&2
    exit 1
    ;;
esac
