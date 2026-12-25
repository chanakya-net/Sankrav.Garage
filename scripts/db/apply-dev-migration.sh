#!/usr/bin/env bash
# migrate (the default) migrates, then resets and checks what the API's login may do. check only runs the checks.
set -euo pipefail
operation="${1:-migrate}"
case "$operation" in
  migrate) script=post-migration-runtime-grants.sql ;;
  check) script=check-dev-privileges.sql ;;
  *) printf 'Use: apply-dev-migration.sh migrate | check\n' >&2; exit 1 ;;
esac
host="${Database__Host:?}"
port="${Database__Port:-5432}"
database="${Database__Database:?}"
migrator="${Database__Username:?}"
[[ "$database" == sankrav_garage && "$migrator" == garage_migrator &&
   "$host" == *.postgres.database.azure.com && "${Database__UseEntraAuth:-}" == true ]]
# Fetch a fresh password for psql after the bundle has finished.
if [[ "$operation" == migrate ]]; then
  /app/efbundle
fi
if [[ -n "${AZURE_FEDERATED_TOKEN_FILE:-}" ]]; then
  # Kubernetes: exchange the pod's own token. curl reads it from the file, so it never appears in the process list.
  if [[ ! -r "$AZURE_FEDERATED_TOKEN_FILE" || ! -s "$AZURE_FEDERATED_TOKEN_FILE" ]]; then
    printf 'AZURE_FEDERATED_TOKEN_FILE is empty or cannot be read.\n' >&2
    exit 1
  fi
  authority="${AZURE_AUTHORITY_HOST:-https://login.microsoftonline.com/}"
  token="$(
    curl --silent --show-error --fail --max-time 15 --proto '=https' \
      --data-urlencode "grant_type=client_credentials" \
      --data-urlencode "client_id=${AZURE_CLIENT_ID:?}" \
      --data-urlencode "scope=https://ossrdbms-aad.database.windows.net/.default" \
      --data-urlencode "client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer" \
      --data-urlencode "client_assertion@$AZURE_FEDERATED_TOKEN_FILE" \
      "${authority%/}/${AZURE_TENANT_ID:?}/oauth2/v2.0/token" |
      jq -er '.access_token | select(type == "string" and length > 0)'
  )"
else
  token="$(
    curl --silent --show-error --fail --max-time 15 --get \
      --header "X-IDENTITY-HEADER: ${IDENTITY_HEADER:?}" \
      --data-urlencode "resource=https://ossrdbms-aad.database.windows.net" \
      --data-urlencode "api-version=2019-08-01" \
      --data-urlencode "client_id=${AZURE_CLIENT_ID:?}" "${IDENTITY_ENDPOINT:?}" |
      jq -er '.access_token | select(type == "string" and length > 0)'
  )"
fi

PGPASSWORD="$token" PGCONNECT_TIMEOUT=15 PGSSLMODE=verify-full PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt \
  psql -X --no-password --host "$host" --port "$port" --dbname "$database" --username "$migrator" \
    -v ON_ERROR_STOP=1 -f "/app/$script"
