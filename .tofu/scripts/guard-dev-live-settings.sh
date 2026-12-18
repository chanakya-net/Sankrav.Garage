#!/usr/bin/env bash
set -euo pipefail

changes="${1:?Expected managed resource changes JSON}"
group="${2:?Expected Dev resource group}"

guard_images() {
  local name="$1" live
  if ! live="$(az containerapp show --resource-group "$group" --name "$name" --output json --only-show-errors \
    --query '{latest:properties.latestRevisionName,ready:properties.latestReadyRevisionName,
      containers:properties.template.containers[].{name:name,image:image}}' 2>/dev/null)" ||
    ! jq -e '(.latest | type=="string" and length>0) and
      (.containers | type=="array" and length>0 and all(.[];
        (.name | type=="string" and length>0) and (.image | type=="string" and length>0)))' <<<"$live" >/dev/null 2>&1; then
    printf 'Could not verify live container images on %s.\n' "$name" >&2
    exit 1
  fi
  if ! jq -e '.latest==.ready' <<<"$live" >/dev/null; then
    printf 'The latest revision on %s is not ready. Start a new infrastructure review when the app is ready.\n' "$name" >&2
    exit 1
  fi
  jq -en --argjson live "$live" --arg name "$name" --slurpfile changes "$changes" '
    first($changes[0][] | select(.type=="azurerm_container_app" and .change.before.name==$name)).change.after as $after |
    [$after.template[]?.container[]?] as $planned |
    all($live.containers[]; . as $current | any($planned[]; .name==$current.name and .image==$current.image))
  ' >/dev/null || {
    printf 'The plan would change a live container image on %s. Review a refreshed plan before applying.\n' "$name" >&2
    exit 1
  }
}

existing_apps="$(jq -r '
  .[] | select(.type=="azurerm_container_app" and .change.before!=null) | .change.before.name |
  if type=="string" and length>0 then . else error("Container App change is missing a name") end
' "$changes")"
if [[ -n "$existing_apps" ]]; then
  while IFS= read -r app; do
    guard_images "$app"
  done <<<"$existing_apps"
fi

new_apps="$(jq -r '
  .[] | select(.type=="azurerm_container_app" and .change.before==null) | .change.after.name |
  if type=="string" and length>0 then . else error("Container App create is missing a name") end
' "$changes")"
if [[ -n "$new_apps" ]]; then
  if ! live_names="$(az containerapp list --resource-group "$group" --output json --only-show-errors \
    --query '[].name' 2>/dev/null)" ||
    ! jq -es 'length==1 and (.[0] | type=="array" and all(.[]; type=="string" and length>0))' \
      <<<"$live_names" >/dev/null 2>&1; then
    printf 'Could not verify new Container App names against Azure.\n' >&2
    exit 1
  fi
  while IFS= read -r app; do
    if ! jq -e --arg name "$app" 'all(.[]; ascii_downcase != ($name | ascii_downcase))' <<<"$live_names" >/dev/null; then
      printf 'The plan would create %s, but it already exists in Azure. Start a new infrastructure review.\n' "$app" >&2
      exit 1
    fi
  done <<<"$new_apps"
fi

# AzureRM reads custom domains as a computed ingress field. A no-refresh
# plan can have an older list, even when the image matches.
if ! jq -e 'all(.[]; .type != "azurerm_container_app_custom_domain")' "$changes" >/dev/null; then
  echo 'Custom domain changes require a reviewed manual import or migration.' >&2
  exit 1
fi
if jq -e 'any(.[]; .type == "azurerm_container_app" and .change.before.name == "sankrav-garage-dev-web")' "$changes" >/dev/null; then
  az containerapp show --resource-group "$group" --name sankrav-garage-dev-web --only-show-errors \
    --query properties.configuration.ingress --output json |
    jq -e --slurpfile changes "$changes" '
      . as $live |
      first($changes[0][] | select(.type == "azurerm_container_app" and .change.before.name == "sankrav-garage-dev-web")).change as $change |
      $change.after.ingress[0] as $next |
      $change.actions == ["update"] and $live.external == true and $next.external_enabled == true and
      $live.allowInsecure == false and $next.allow_insecure_connections == false and
      $live.targetPort == $next.target_port and
      ($live.customDomains | length) == ($next.custom_domain | length) and
      ($change.after_unknown.ingress[0].custom_domain // false) != true and
      all($live.customDomains[]?; . as $domain |
        any($next.custom_domain[]?; .name == $domain.name and
          .certificate_binding_type == $domain.bindingType and .certificate_id == $domain.certificateId))
    ' >/dev/null || { echo 'Unsafe Garage ingress or custom domain change. Review a refreshed plan.' >&2; exit 1; }
fi

guard_secrets() {
  local name="$1" pattern="$2" live
  if ! jq -e --arg name "$name" '
    any(.[]; .type=="azurerm_container_app" and .change.before.name == $name)
  ' "$changes" >/dev/null; then
    return
  fi
  live="$(az containerapp show --resource-group "$group" --name "$name" --output json --only-show-errors \
    --query '{env:properties.template.containers[0].env,secrets:properties.configuration.secrets}')"
  jq -en --argjson live "$live" --arg name "$name" --arg pattern "$pattern" --slurpfile changes "$changes" '
    [$changes[0][] | select(.type=="azurerm_container_app" and .change.before.name==$name)][0].change.after as $after |
    [$after.template[]?.container[]?.env[]?] as $planned_env |
    all($live.env[]? | select(.name | test($pattern)); . as $setting |
      any($planned_env[]; .name==$setting.name and
        (.secret_name // "") == ($setting.secretRef // "") and (
          (.value // "") == ($setting.value // "")
        )) and
      (if $setting.secretRef then
        (first($live.secrets[]? | select(.name==$setting.secretRef)) // {}) as $live_secret |
        any($after.secret[]?; .name==$live_secret.name and
          .key_vault_secret_id==$live_secret.keyVaultUrl and
          (.identity | ascii_downcase)==($live_secret.identity | ascii_downcase))
      else true end)
    )
  ' >/dev/null || {
    printf 'The plan would change live secret settings on %s. Reconcile them before applying.\n' "$name" >&2
    exit 1
  }
}

guard_secrets sankrav-garage-dev-api '^(Email__(Host|Username|Password|FromAddress)$|Push__|Documents__|Jwt__|RateLimiting__)'
