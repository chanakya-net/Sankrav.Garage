#!/usr/bin/env bash
set -euo pipefail
# No published ports or external network. Only the two Entra catalog functions are simulated.
id=$(docker run -d --rm --network none -e POSTGRES_HOST_AUTH_METHOD=trust -v "$PWD/scripts/db:/sql:ro" postgres:17)
trap 'docker stop "$id" >/dev/null' EXIT
for _ in {1..30}; do
  if docker exec "$id" pg_isready -h 127.0.0.1 -U postgres; then break; fi
  sleep 1
done
psql_cmd() { docker exec -i "$id" psql -X -v ON_ERROR_STOP=1 "$@"; }
psql_cmd -U postgres <<'SQL'
CREATE DATABASE sankrav_garage_dev;
CREATE DATABASE intelibill_dev;
CREATE DATABASE intelibill_licensing_dev;
REVOKE ALL ON DATABASE intelibill_dev, intelibill_licensing_dev FROM PUBLIC;
CREATE ROLE "id-app-dev";
CREATE ROLE "id-migrator-dev";
CREATE ROLE "id-licensing-app-dev";
CREATE ROLE "id-licensing-migrator-dev";
CREATE FUNCTION pg_catalog.pgaadauth_create_principal_with_oid(text,text,text,boolean,boolean)
RETURNS void LANGUAGE plpgsql AS $$BEGIN EXECUTE format('CREATE ROLE %I LOGIN',$1); END$$;
CREATE FUNCTION pg_catalog.pgaadauth_list_principals(boolean)
RETURNS TABLE(rolname name, objectid text,principaltype text,isadmin int) LANGUAGE sql AS $$
  SELECT * FROM (VALUES ('id-garage-app-dev'::name,'00000000-0000-0000-0000-000000000001','service',0),('id-garage-migrator-dev'::name,'00000000-0000-0000-0000-000000000002','service',0)) AS t
$$;
SQL
for _ in 1 2; do
  psql_cmd -U postgres -v app_dev_oid=00000000-0000-0000-0000-000000000001 -v mig_dev_oid=00000000-0000-0000-0000-000000000002 -f /sql/bootstrap-environment-databases.sql
done
docker run --rm --network "container:$id" -e 'ConnectionStrings__GarageDatabase=Host=127.0.0.1;Database=sankrav_garage_dev;Username=id-garage-migrator-dev' "${1:?migration image}"
for _ in 1 2; do
  psql_cmd -U id-garage-migrator-dev -d sankrav_garage_dev -f /sql/post-migration-runtime-grants.sql
  psql_cmd -U id-garage-app-dev -d sankrav_garage_dev -f /sql/verify-dev-runtime-isolation.sql
done

psql_cmd -U id-garage-migrator-dev -d sankrav_garage_dev -c 'GRANT UPDATE ON work_entries TO "id-garage-app-dev"'
if psql_cmd -U id-garage-app-dev -d sankrav_garage_dev -f /sql/verify-dev-runtime-isolation.sql; then
  echo "Expected unsafe runtime grants to fail verification" >&2
  exit 1
fi
