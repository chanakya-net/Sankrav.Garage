#!/usr/bin/env bash
set -euo pipefail
# No published ports or external network. Azure's administrator is simulated as a login without superuser rights, and only
# the two Entra catalog functions are stand-ins.
id=$(docker run -d --rm --network none -e POSTGRES_HOST_AUTH_METHOD=trust -v "$PWD/scripts/db:/sql:ro" postgres:17)
trap 'docker stop "$id" >/dev/null' EXIT
for _ in {1..30}; do
  if docker exec "$id" pg_isready -h 127.0.0.1 -U postgres; then break; fi
  sleep 1
done
psql_cmd() { docker exec -i "$id" psql -X -v ON_ERROR_STOP=1 "$@"; }
link_logins() {
  psql_cmd -U entra_admin -d postgres -v app_oid=00000000-0000-0000-0000-000000000001 \
    -v migrator_oid=00000000-0000-0000-0000-000000000002 -f /sql/bootstrap-environment-databases.sql
}
expect_failure() {
  local reason=$1
  shift
  if "$@"; then
    printf 'Expected a failure: %s\n' "$reason" >&2
    exit 1
  fi
}

psql_cmd -U postgres <<'SQL'
CREATE ROLE azure_pg_admin NOLOGIN CREATEROLE CREATEDB;
CREATE ROLE entra_admin LOGIN CREATEROLE CREATEDB IN ROLE azure_pg_admin;
CREATE ROLE other_app LOGIN;
CREATE DATABASE sankrav_garage OWNER azure_pg_admin;
CREATE DATABASE other_application OWNER azure_pg_admin;
REVOKE ALL ON DATABASE other_application FROM PUBLIC;
CREATE FUNCTION pg_catalog.pgaadauth_create_principal_with_oid(text,text,text,boolean,boolean)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER AS $$BEGIN
  EXECUTE format('CREATE ROLE %I LOGIN',$1);
  EXECUTE format('GRANT %I TO %I WITH ADMIN TRUE, INHERIT FALSE, SET FALSE',$1,session_user);
END$$;
CREATE FUNCTION pg_catalog.pgaadauth_list_principals(boolean)
RETURNS TABLE(rolname name, objectid text,principaltype text,isadmin int) LANGUAGE sql AS $$
  SELECT * FROM (VALUES ('garage_app'::name,'00000000-0000-0000-0000-000000000001','service',0),('garage_migrator'::name,'00000000-0000-0000-0000-000000000002','service',0)) AS t
$$;
\connect sankrav_garage
ALTER SCHEMA public OWNER TO azure_pg_admin;
SQL
link_logins
link_logins
docker run --rm --network "container:$id" -e 'ConnectionStrings__GarageDatabase=Host=127.0.0.1;Database=sankrav_garage;Username=garage_migrator' "${1:?migration image}"
for _ in 1 2; do
  psql_cmd -U garage_migrator -d sankrav_garage -f /sql/post-migration-runtime-grants.sql
  psql_cmd -U garage_app -d sankrav_garage -f /sql/verify-dev-runtime-isolation.sql
done
link_logins
verify=(psql_cmd -U garage_app -d sankrav_garage -f /sql/verify-dev-runtime-isolation.sql)
"${verify[@]}"

psql_cmd -U postgres -c 'GRANT CONNECT ON DATABASE other_application TO PUBLIC'
expect_failure 'Garage can open another application database' link_logins
expect_failure 'the runtime check misses the open database' "${verify[@]}"
psql_cmd -U postgres -c 'REVOKE CONNECT ON DATABASE other_application FROM PUBLIC'

psql_cmd -U postgres -c 'GRANT CONNECT ON DATABASE sankrav_garage TO other_app'
expect_failure 'another application can open the Garage database' link_logins
psql_cmd -U postgres -c 'REVOKE CONNECT ON DATABASE sankrav_garage FROM other_app'
link_logins

psql_cmd -U garage_migrator -d sankrav_garage -c 'GRANT UPDATE ON work_entries TO garage_app'
expect_failure 'unsafe runtime grants pass verification' "${verify[@]}"
