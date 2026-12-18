#!/usr/bin/env bash
# Garage does not own firewall rules. Check every advertised address against the actual ranges.
set -euo pipefail
group="${1:?resource group}"
server="${2:?PostgreSQL server}"
environment="${3:?Container Apps environment}"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
az containerapp env show -g "$group" -n "$environment" --query id -o tsv >"$work/environment"
for app in api web migrate; do
  command=(containerapp)
  if [[ "$app" == migrate ]]; then command+=(job); fi
  az "${command[@]}" show -g "$group" -n "sankrav-garage-dev-$app" -o json \
    --query '{env:properties.environmentId || properties.managedEnvironmentId,ips:properties.outboundIpAddresses}' >"$work/$app"
done
az postgres flexible-server firewall-rule list -g "$group" --server-name "$server" --output json >"$work/rules"
python3 - "$work" <<'PY'
import ipaddress, json, pathlib, sys
root = pathlib.Path(sys.argv[1])
environment = (root / 'environment').read_text().strip().lower()
def read(name):
    return json.loads((root / name).read_text())
def ipv4(value):
    ip = ipaddress.IPv4Address(value)
    if ip.is_unspecified:
        raise SystemExit("An all-Azure rule cannot substitute for explicit egress rules")
    return ip
ranges = [(ipv4(r['startIpAddress']), ipv4(r['endIpAddress'])) for r in read('rules')]
for app in ('api', 'web', 'migrate'):
    live = read(app)
    if not environment or live['env'].lower() != environment or not isinstance(live['ips'],list) or not live['ips']:
        raise SystemExit(f'Cannot verify {app} environment or addresses')
    for value in live['ips']:
        ip = ipv4(value)
        if not any(start <= ip <= end for start,end in ranges):
            raise SystemExit(f'{app} egress missing from PostgreSQL firewall. Reconcile in Retail.')
print('Garage egress verified for both apps and the migration job')
PY
