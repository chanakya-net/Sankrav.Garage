#!/usr/bin/env bash
# Run the full review and apply driver against local Azure, GitHub and OpenTofu doubles.
set -euo pipefail
driver="$(cd "$(dirname "$0")/.." && pwd)/dev-infrastructure.sh"
fixture="$(mktemp -d)"
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
export fixture PATH="$fixture:$PATH" GITHUB_REPOSITORY=owner/repo
export GITHUB_STEP_SUMMARY="$fixture/summary" GITHUB_OUTPUT="$fixture/out" STATE_ACCOUNT=state
export TF_VAR_subscription_id=sub TF_VAR_resource_group_name=group TF_VAR_postgres_server_name=db
export TF_VAR_container_app_env_name=env TF_VAR_key_vault_name=vault TF_VAR_photo_storage_account_name=photos
export TF_VAR_bootstrap_image=placeholder TF_VAR_secret_officer_object_ids='[]' TF_VAR_garage_hostname=''
cat >az <<'SH'
#!/usr/bin/env bash
case "$*" in
  'account show'*) echo sub ;;
  'containerapp env show'*) echo /env ;;
  *'outboundIpAddresses'*) echo '{"env":"/env","ips":["10.0.0.1"]}' ;;
  'postgres flexible-server firewall-rule list'*) echo '[{"startIpAddress":"10.0.0.1","endIpAddress":"10.0.0.2"}]' ;;
  *) exit 1 ;;
esac
SH
cat >tofu <<'SH'
#!/usr/bin/env bash
case "$2" in
  init|validate) exit 0 ;;
  plan) exit 2 ;;
  show) cat "$fixture/changes" ;;
  apply) touch "$fixture/applied" ;;
  *) exit 1 ;;
esac
SH
cat >gh <<'SH'
#!/usr/bin/env bash
cat "$fixture/approval"
SH
chmod +x az tofu gh
echo '{"resource_changes":[{"address":"test","type":"azurerm_key_vault","name":"garage","mode":"managed","change":{"actions":["update"],"after":{"name":"private"}}}]}' >changes
echo '{}' >approval
if "$driver" plan >/dev/null; then exit 1; fi
echo '{"protection_rules":[{"type":"required_reviewers","reviewers":[{}]}]}' >approval
"$driver" plan >/dev/null
if grep -q private summary; then exit 1; fi
REVIEWED_PLAN_DIGEST="$(sed -n 's/^digest=//p' out)"
export REVIEWED_PLAN_DIGEST
[[ "$REVIEWED_PLAN_DIGEST" =~ ^[a-f0-9]{64}$ ]]
cp changes original
sed 's/private/drift/' original >changes
if "$driver" apply >/dev/null 2>&1; then exit 1; fi
test ! -e applied
cp original changes
"$driver" apply >/dev/null
test -e applied
