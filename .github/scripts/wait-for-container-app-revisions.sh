#!/usr/bin/env bash
set -euo pipefail

fail() {
  printf 'Error: %s\n' "$1" >&2
  exit 1
}

[[ "$#" -eq 2 || "$#" -eq 3 ]] ||
  fail "usage: wait-for-container-app-revisions.sh RESOURCE_GROUP API_NAME [WEB_NAME]"

resource_group="$1"
api_name="$2"
web_name="${3:-}"

max_polls="${MAX_POLLS:-60}"
poll_interval_seconds="${POLL_INTERVAL_SECONDS:-5}"

[[ -n "${resource_group}" ]] || fail "resource group must not be empty"
[[ -n "${api_name}" ]] || fail "API app name must not be empty"
[[ "$#" -eq 2 || -n "${web_name}" ]] || fail "web app name must not be empty"
[[ "${max_polls}" =~ ^[1-9][0-9]*$ ]] || fail "MAX_POLLS must be a positive integer"
[[ "${poll_interval_seconds}" =~ ^[0-9]+$ ]] ||
  fail "POLL_INTERVAL_SECONDS must be a non-negative integer"
command -v az >/dev/null 2>&1 || fail "Azure CLI is required"
command -v curl >/dev/null 2>&1 || fail "curl is required"
command -v jq >/dev/null 2>&1 || fail "jq is required"

revision_query='[?properties.active].{
  name:name,health:properties.healthState,running:properties.runningState,image:properties.template.containers[0].image
}'

healthy_revision() {
  jq -e --arg image "$1" '
    type == "array" and
    length == 1 and
    .[0].name != null and
    ($image == "" or .[0].image == $image) and
    .[0].health == "Healthy" and
    (
      .[0].running == "Running" or
      .[0].running == "RunningAtMaxScale" or
      .[0].running == "ScaledToZero"
    )
  ' >/dev/null 2>&1
}

revisions() {
  az containerapp revision list \
    --resource-group "${resource_group}" --name "$1" \
    --query "${revision_query}" --output json 2>/dev/null || true
}

web_routes_are_ready() {
  local web_fqdn root_status
  web_fqdn="$(
    az containerapp show --resource-group "${resource_group}" --name "${web_name}" \
      --query properties.configuration.ingress.fqdn --output tsv 2>/dev/null || true
  )"
  [[ -n "${web_fqdn}" ]] || return 1

  root_status="$(curl --silent --max-time 15 --output /dev/null --write-out '%{http_code}' "https://${web_fqdn}/")"
  [[ "${root_status}" == 200 ]] || return 1
  curl --silent --fail --max-time 15 "https://${web_fqdn}/health" |
    jq -e '.status == "ok"' >/dev/null 2>&1 || return 1
  printf 'Healthy API/web revisions and public routes verified at https://%s.\n' "${web_fqdn}"
}

for ((poll = 1; poll <= max_polls; poll++)); do
  if healthy_revision "${EXPECTED_API_IMAGE:-}" <<<"$(revisions "$api_name")"; then
    if [[ -z "$web_name" ]]; then
      printf 'Healthy revision verified for %s.\n' "$api_name"
      exit 0
    fi
    if healthy_revision "${EXPECTED_WEB_IMAGE:-}" <<<"$(revisions "$web_name")" && web_routes_are_ready; then
      exit 0
    fi
  fi

  if ((poll < max_polls && poll_interval_seconds > 0)); then
    sleep "${poll_interval_seconds}"
  fi
done

fail "Expected revisions or public routes did not become healthy within ${max_polls} polls"
