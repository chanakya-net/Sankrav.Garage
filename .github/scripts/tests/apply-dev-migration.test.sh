#!/usr/bin/env bash
set -euo pipefail
# Runs the migration script with stand-ins for the bundle, curl and psql. Needs no network, database or Azure access.
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
mkdir "$work/bin"
sed "s|/app/|$work/|g" scripts/db/apply-dev-migration.sh >"$work/migrate.sh"
printf 'pod-token' >"$work/token"
: >"$work/empty"
cat >"$work/efbundle" <<'SH'
#!/usr/bin/env bash
: >"$WORK/migrated"
SH
cat >"$work/bin/curl" <<'SH'
#!/usr/bin/env bash
printf '%s\n' "$@" >"$WORK/curl-args"
printf '%s' "$CURL_ANSWER"
exit "${CURL_EXIT:-0}"
SH
cat >"$work/bin/psql" <<'SH'
#!/usr/bin/env bash
printf '%s' "$PGPASSWORD" >"$WORK/password"
printf '%s\n' "$@" >"$WORK/psql-args"
SH
chmod +x "$work/efbundle" "$work/bin/curl" "$work/bin/psql"

run() {
  rm -f "$work/curl-args" "$work/password" "$work/migrated" "$work/psql-args"
  env -i PATH="$work/bin:$PATH" WORK="$work" CURL_ANSWER='{"access_token":"database-token"}' \
    Database__Host=example.postgres.database.azure.com Database__Database=sankrav_garage \
    Database__Username=garage_migrator Database__UseEntraAuth=true AZURE_CLIENT_ID=migrator-client "$@" \
    bash "$work/migrate.sh" ${operation:+"$operation"} 2>"$work/errors"
}
sent() { grep -Fxq -- "$1" "$work/curl-args"; }
connects() {
  run "$@"
  [[ "$(<"$work/password")" == database-token ]]
}
refuses() {
  local reason=$1
  shift
  if run "$@"; then
    printf 'Expected a failure: %s\n' "$reason" >&2
    exit 1
  fi
  if [[ -e "$work/password" ]]; then
    printf 'Connected to the database: %s\n' "$reason" >&2
    exit 1
  fi
}
container_apps=(IDENTITY_ENDPOINT=http://localhost:42356/msi/token IDENTITY_HEADER=header)
kubernetes=(AZURE_FEDERATED_TOKEN_FILE="$work/token" AZURE_TENANT_ID=tenant)

for token_file in '' AZURE_FEDERATED_TOKEN_FILE=; do
  connects "${container_apps[@]}" ${token_file:+"$token_file"}
  sent http://localhost:42356/msi/token
  sent 'X-IDENTITY-HEADER: header'
  sent client_id=migrator-client
done

for operation in '' migrate; do
  connects "${kubernetes[@]}"
  [[ -e "$work/migrated" ]]
  grep -Fxq "$work/post-migration-runtime-grants.sql" "$work/psql-args"
done
operation=check connects "${kubernetes[@]}"
[[ ! -e "$work/migrated" ]]
grep -Fxq "$work/check-dev-privileges.sql" "$work/psql-args"
operation=drop refuses 'an unknown operation' "${kubernetes[@]}"
[[ ! -e "$work/migrated" ]]
operation=

connects "${kubernetes[@]}" "${container_apps[@]}"
sent https://login.microsoftonline.com/tenant/oauth2/v2.0/token
sent client_id=migrator-client
sent grant_type=client_credentials
sent client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
sent scope=https://ossrdbms-aad.database.windows.net/.default
sent "client_assertion@$work/token"
if grep -Fq pod-token "$work/curl-args" "$work/errors"; then
  printf 'The pod token was exposed.\n' >&2
  exit 1
fi
for authority in https://login.example.com https://login.example.com/; do
  connects "${kubernetes[@]}" AZURE_AUTHORITY_HOST="$authority"
  sent https://login.example.com/tenant/oauth2/v2.0/token
done

refuses 'no tenant' AZURE_FEDERATED_TOKEN_FILE="$work/token" "${container_apps[@]}"
refuses 'no client' "${kubernetes[@]}" AZURE_CLIENT_ID=
refuses 'missing token file' "${kubernetes[@]}" AZURE_FEDERATED_TOKEN_FILE="$work/missing" "${container_apps[@]}"
refuses 'empty token file' "${kubernetes[@]}" AZURE_FEDERATED_TOKEN_FILE="$work/empty" "${container_apps[@]}"
refuses 'no identity service' IDENTITY_HEADER=header
for mode in kubernetes container_apps; do
  settings="${mode}[@]"
  refuses "$mode: sign-in refused" "${!settings}" CURL_EXIT=22 CURL_ANSWER=
  refuses "$mode: no token in the answer" "${!settings}" CURL_ANSWER='{"error":"invalid_client"}'
done
