#!/usr/bin/env bash
# Called only for the garage stack. Never send credentials to the public smoke endpoint.
set -euo pipefail

group="${1:?Expected the Dev resource group}"
host="${2:-}"
[[ -n "$host" ]] || exit 0

if [[ ${#host} -gt 253 || ! "$host" =~ ^garage(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+\.[a-z]{2,63}$ ]]; then
  echo 'Expected a bare garage subdomain.' >&2
  exit 1
fi

az containerapp show --resource-group "$group" --name sankrav-garage-dev-web --only-show-errors \
  --query properties.configuration.ingress.customDomains --output json |
  jq -e --arg host "$host" 'any(.[]?; .name == $host and .bindingType == "SniEnabled" and
    ((.certificateId // "") | test("/managedCertificates/[^/]+$"; "i")))' >/dev/null ||
  { echo 'Missing verified garage hostname or managed certificate.' >&2; exit 1; }

for path in / /health; do
  status="$(curl --silent --max-time 15 --retry 2 --output /dev/null --write-out '%{http_code}' "https://$host$path")"
  [[ "$status" == 200 ]] || { echo 'Garage custom HTTPS check failed.' >&2; exit 1; }
done
