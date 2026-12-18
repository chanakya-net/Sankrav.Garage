#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
temp="$(mktemp -d)"
trap 'rm -rf -- "$temp"' EXIT
cd "$temp"
export PATH="$temp:$PATH"
reject() { if "$@" >/dev/null 2>&1; then echo "Unexpected success $*"; exit 1; fi; }
cat > az <<'SH'
#!/usr/bin/env bash
case "$*" in
  'containerapp env show'*) echo /env ;;
  *'latestRevisionName'*) echo '{"latest":"new","ready":"new","containers":[{"name":"api","image":"live"}]}' ;;
  *'template.containers[0].env'*) echo '{"env":[{"name":"Email__Password","secretRef":"smtp"}]}' ;;
  *'outboundIpAddresses'*) echo '{"env":"/env","ips":["10.0.0.1"]}' ;;
  'postgres flexible-server firewall-rule list'*) cat rules ;;
  *) exit 1 ;;
esac
SH
chmod +x az
echo '[{"startIpAddress":"10.0.0.1","endIpAddress":"10.0.0.2"}]' >rules
"$root/check-container-app-egress.sh" group db env
echo '[]' >rules
reject "$root/check-container-app-egress.sh" group db env
"$root/check-garage-hostname.sh" group ''
reject "$root/check-garage-hostname.sh" group 'https://garage.test/path'
echo '[]' >changes
"$root/guard-dev-live-settings.sh" changes group
echo '[{"type":"azurerm_container_app","change":{"before":{"name":"sankrav-garage-dev-api"},"after":{"template":[{"container":[{"name":"api","image":"old"}]}]}}}]' >changes
reject "$root/guard-dev-live-settings.sh" changes group
sed 's/"old"/"live"/' changes >settings
reject "$root/guard-dev-live-settings.sh" settings group
echo '{"resource_changes":[{"mode":"managed","address":"private","type":"app","name":"api","change":{"actions":["update"],"after":"private"}}]}' |
  jq -r -f "$root/public-plan-summary.jq" >summary
grep -q 'app.api' summary
if grep -q private summary; then exit 1; fi
