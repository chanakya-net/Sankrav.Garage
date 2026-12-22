-- Create Garage's two database logins for Azure, each linked to the managed identity that uses it. No login gets a password.
-- Run with psql on the "postgres" database as the server's Microsoft Entra administrator, and pass the identities'
-- object (principal) IDs: -v app_oid=... -v migrator_oid=...
-- Safe to repeat. The server is shared, so this changes nothing that belongs to another application.
\set ON_ERROR_STOP on
BEGIN;

DO $$ BEGIN
  IF current_database() <> 'postgres' THEN
    RAISE EXCEPTION 'Start in the postgres database';
  END IF;
  IF NOT EXISTS (SELECT FROM pg_database WHERE datname = 'sankrav_garage') THEN
    RAISE EXCEPTION 'Database sankrav_garage is missing: create it with OpenTofu first';
  END IF;
END $$;

SELECT pg_advisory_xact_lock(hashtext('sankrav.garage.database-roles'));

CREATE TEMP TABLE desired_roles (role_name name PRIMARY KEY, object_id uuid NOT NULL UNIQUE) ON COMMIT DROP;
INSERT INTO desired_roles VALUES
  ('garage_app', :'app_oid'),
  ('garage_migrator', :'migrator_oid');

SELECT format(
  'SELECT * FROM pg_catalog.pgaadauth_create_principal_with_oid(%L, %L, %L, false, false)',
  role_name, object_id, 'service'
)
FROM desired_roles AS desired
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = desired.role_name)
\gexec

-- A login that already existed must belong to the intended identity and hold no special powers.
DO $$ BEGIN
  IF EXISTS (
    SELECT FROM desired_roles AS desired
    LEFT JOIN pg_catalog.pgaadauth_list_principals(false) AS principal
      ON principal.rolname = desired.role_name AND principal.objectid = desired.object_id::text
        AND principal.principaltype = 'service' AND principal.isadmin = 0
    LEFT JOIN pg_roles AS db_role ON db_role.rolname = desired.role_name
    WHERE principal.rolname IS NULL OR db_role.oid IS NULL OR NOT db_role.rolcanlogin
      OR db_role.rolsuper OR db_role.rolcreatedb OR db_role.rolcreaterole OR db_role.rolbypassrls OR db_role.rolreplication
      OR EXISTS (SELECT FROM pg_auth_members WHERE member = db_role.oid)
  ) THEN
    RAISE EXCEPTION 'Unexpected identity link or role privileges';
  END IF;
END $$;

-- Garage may not use up the connections that other applications on this server need.
ALTER ROLE garage_app CONNECTION LIMIT 15;

REVOKE ALL ON DATABASE sankrav_garage FROM PUBLIC, garage_app, garage_migrator;
GRANT CONNECT ON DATABASE sankrav_garage TO garage_app, garage_migrator;

-- Another application's settings are not changed here. Stop if they, or a stray grant, defeat the isolation.
DO $$
DECLARE
  open_database name;
  stranger text;
BEGIN
  SELECT d.datname INTO open_database FROM pg_database d, desired_roles r
  WHERE d.datallowconn AND NOT d.datistemplate
    AND d.datname NOT IN ('sankrav_garage', 'postgres', 'azure_maintenance', 'azure_sys')
    AND has_database_privilege(r.role_name, d.oid, 'CONNECT')
  LIMIT 1;
  IF open_database IS NOT NULL THEN
    RAISE EXCEPTION 'Garage can connect to database %. Its owner must revoke CONNECT from PUBLIC', open_database;
  END IF;

  SELECT coalesce(r.rolname, 'PUBLIC') INTO stranger
  FROM pg_database d
  CROSS JOIN LATERAL aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) AS a
  LEFT JOIN pg_roles r ON r.oid = a.grantee
  WHERE d.datname = 'sankrav_garage' AND a.privilege_type = 'CONNECT' AND a.grantee <> d.datdba
    AND NOT coalesce(r.rolsuper, false)
    AND coalesce(r.rolname, '') NOT IN ('garage_app', 'garage_migrator', 'azure_pg_admin')
  LIMIT 1;
  IF stranger IS NOT NULL THEN
    RAISE EXCEPTION '% can connect to the Garage database', stranger;
  END IF;
END $$;

-- Handing over the public schema needs a temporary membership, because the administrator is not a superuser on Azure.
GRANT garage_migrator TO CURRENT_USER WITH INHERIT TRUE, SET TRUE;
COMMIT;

\connect sankrav_garage
BEGIN;
-- Azure gives the public schema to its own administrator role. Migrations need it to belong to their login.
-- After the first run the administrator changes its grants through the temporary membership.
SELECT pg_get_userbyid(nspowner) <> 'garage_migrator' AS needs_schema_handover
FROM pg_namespace WHERE nspname = 'public' \gset
\if :needs_schema_handover
  GRANT CREATE ON DATABASE sankrav_garage TO garage_migrator;
  ALTER SCHEMA public OWNER TO garage_migrator;
  REVOKE CREATE ON DATABASE sankrav_garage FROM garage_migrator;
\endif
SET LOCAL ROLE garage_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC, garage_app;
GRANT USAGE ON SCHEMA public TO garage_app;
-- Start new tables with read/insert only. The migration's grants script then allows changes where they are needed.
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT ON TABLES TO garage_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO garage_app;
RESET ROLE;
REVOKE garage_migrator FROM CURRENT_USER GRANTED BY CURRENT_USER;
COMMIT;

SELECT has_schema_privilege('garage_migrator', 'public', 'CREATE') AS migrator_can_create \gset
\echo 'Expect t, or migrations cannot create tables:' :migrator_can_create
