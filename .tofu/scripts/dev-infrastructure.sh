#!/usr/bin/env bash
set -euo pipefail
umask 077

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
dev_root="$(cd "$script_dir/../envs/dev" && pwd)"
mode="${1:?Expected plan or apply}"
[[ "$mode" == plan || "$mode" == apply ]]
required=(
  STATE_ACCOUNT
  TF_VAR_subscription_id
  TF_VAR_resource_group_name
  TF_VAR_postgres_server_name
  TF_VAR_key_vault_name
  TF_VAR_photo_storage_account_name
  TF_VAR_container_app_env_name
  TF_VAR_bootstrap_image
  TF_VAR_secret_officer_object_ids
)
for name in "${required[@]}"; do
  if [[ -z "${!name:-}" ]]; then
    printf 'Required GitHub variable is empty: %s\n' "$name" >&2
    exit 1
  fi
done

: "${TF_VAR_subscription_id:?}" "${TF_VAR_resource_group_name:?}" "${TF_VAR_postgres_server_name:?}" "${TF_VAR_container_app_env_name:?}"
test "$(az account show --query id -o tsv)" = "$TF_VAR_subscription_id"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
plan="$work/dev.tfplan"
plan_json="$work/plan.json"
group="$TF_VAR_resource_group_name"
postgres="$TF_VAR_postgres_server_name"

tofu -chdir="$dev_root" init -input=false -lockfile=readonly \
  -backend-config="subscription_id=$TF_VAR_subscription_id" \
  -backend-config="resource_group_name=$group" \
  -backend-config="storage_account_name=$STATE_ACCOUNT"
tofu -chdir="$dev_root" validate
bash "$script_dir/check-container-app-egress.sh" "$group" "$postgres" "$TF_VAR_container_app_env_name"
# The plan identity reads state without the app secret-listing privilege used by provider refresh.
exit_code=0
tofu -chdir="$dev_root" plan -input=false -lock=false -refresh=false -no-color \
  -detailed-exitcode -out="$plan" >"$work/plan.log" 2>&1 || exit_code=$?
if [[ "$exit_code" != 0 && "$exit_code" != 2 ]]; then
  printf 'OpenTofu failed to plan Dev infrastructure (exit %s). Inspect with an authorized local preview.\n' "$exit_code" >&2
  exit 1
fi
tofu -chdir="$dev_root" show -json "$plan" >"$plan_json"
jq -ecS '
  [.resource_changes[]? | select(.mode=="managed" and .change.actions!=["no-op"])] | sort_by(.address)
' "$plan_json" >"$work/changes.json"
has_changes="$(jq -r 'length > 0' "$work/changes.json")"
digest="$(sha256sum "$work/changes.json" | cut -d ' ' -f 1)"

bash "$script_dir/check-garage-hostname.sh" "$group" "${TF_VAR_garage_hostname:-}"

if [[ "$mode" == plan ]]; then
  gh api "repos/$GITHUB_REPOSITORY/environments/dev-infra" |
    jq -e 'any(.protection_rules[]?; .type == "required_reviewers" and (.reviewers | length > 0))' >/dev/null
  bash "$script_dir/guard-dev-live-settings.sh" "$work/changes.json" "$group"
  printf 'has_changes=%s\ndigest=%s\n' "$has_changes" "$digest" >>"${GITHUB_OUTPUT:?}"
  {
    printf '## Dev infrastructure\n\n'
    if [[ "$has_changes" == true ]]; then
      printf 'Review the resource changes before approving the Dev infrastructure job.\n\n'
      jq -r -f "$script_dir/public-plan-summary.jq" "$plan_json"
    else
      printf 'The Dev plan has no resource changes.\n'
    fi
  } >>"${GITHUB_STEP_SUMMARY:?}"
  exit 0
fi

if [[ "$has_changes" != true || "$digest" != "${REVIEWED_PLAN_DIGEST:?}" ]]; then
  printf 'The current plan differs from the reviewed plan. Start a new run for review.\n' >&2
  exit 1
fi
jq -e 'all(.[]; (.change.actions | index("delete") == null) and
  (.type | IN("azurerm_container_app_environment","azurerm_resource_group","azurerm_postgresql_flexible_server","azurerm_postgresql_flexible_server_firewall_rule") | not))' "$work/changes.json" >/dev/null ||
  { printf 'Deletion or shared resource changes require the manual Dev runbook.\n' >&2; exit 1; }
bash "$script_dir/guard-dev-live-settings.sh" "$work/changes.json" "$group"
tofu -chdir="$dev_root" apply -input=false -lock-timeout=60s "$plan" >"$work/apply.log" 2>&1 ||
  { printf 'Dev apply failed. Inspect the recorded state using the Dev runbook.\n' >&2; exit 1; }
"$script_dir/check-container-app-egress.sh" "$group" "$postgres" "$TF_VAR_container_app_env_name"
bash "$script_dir/check-garage-hostname.sh" "$group" "${TF_VAR_garage_hostname:-}"
