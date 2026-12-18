#!/usr/bin/env bash
set -euo pipefail
host="${Database__Host:?}"
port="${Database__Port:-5432}"
database="${Database__Database:?}"
migrator="${Database__Username:?}"
[[ "$database" == sankrav_garage_dev && "$migrator" == id-garage-migrator-dev &&
   "$host" == *.postgres.database.azure.com && "${Database__UseEntraAuth:-}" == true ]]
# Fetch a fresh password for psql after the bundle has finished.
/app/efbundle
token="$(
  curl --silent --show-error --fail --max-time 15 --get \
    --header "X-IDENTITY-HEADER: ${IDENTITY_HEADER:?}" \
    --data-urlencode "resource=https://ossrdbms-aad.database.windows.net" \
    --data-urlencode "api-version=2019-08-01" \
    --data-urlencode "client_id=${AZURE_CLIENT_ID:?}" "${IDENTITY_ENDPOINT:?}" |
    jq -er '.access_token | select(type == "string" and length > 0)'
)"

PGPASSWORD="$token" PGCONNECT_TIMEOUT=15 PGSSLMODE=verify-full PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt \
  psql -X --no-password --host "$host" --port "$port" --dbname "$database" --username "$migrator" \
    -v ON_ERROR_STOP=1 -f /app/post-migration-runtime-grants.sql
