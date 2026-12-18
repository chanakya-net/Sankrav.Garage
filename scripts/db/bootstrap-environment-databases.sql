-- Run from postgres as Entra admin with -v app_dev_oid=... -v mig_dev_oid=...
\set ON_ERROR_STOP on
BEGIN;

DO $$ BEGIN
  IF current_database() <> 'postgres' THEN
    RAISE EXCEPTION 'Dev role registration must start in the postgres database';
  END IF;
END $$;

SELECT pg_advisory_xact_lock(hashtext('garage.dev.database-roles'));

CREATE TEMP TABLE desired_dev_roles (role_name name PRIMARY KEY, object_id uuid NOT NULL UNIQUE) ON COMMIT DROP;
INSERT INTO desired_dev_roles VALUES
  ('id-garage-app-dev', :'app_dev_oid'),
  ('id-garage-migrator-dev', :'mig_dev_oid');

-- A PostgreSQL role with a matching name must already have the intended Entra mapping.
SELECT format(
  'SELECT * FROM pg_catalog.pgaadauth_create_principal_with_oid(%L, %L, %L, false, false)',
  role_name, object_id, 'service'
)
FROM desired_dev_roles AS desired
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = desired.role_name)
\gexec

DO $$ BEGIN
  IF EXISTS (
    SELECT FROM desired_dev_roles AS desired
    LEFT JOIN pg_catalog.pgaadauth_list_principals(false) AS principal
      ON principal.rolname = desired.role_name AND principal.objectid = desired.object_id::text
        AND principal.principaltype = 'service' AND principal.isadmin = 0
    LEFT JOIN pg_roles AS db_role ON db_role.rolname = desired.role_name
    WHERE principal.rolname IS NULL OR db_role.oid IS NULL OR NOT db_role.rolcanlogin
      OR db_role.rolsuper OR db_role.rolcreatedb OR db_role.rolcreaterole OR db_role.rolbypassrls OR db_role.rolreplication
      OR EXISTS (SELECT FROM pg_auth_members WHERE member = db_role.oid)
  ) THEN
    RAISE EXCEPTION 'Unexpected Dev managed-identity mapping or role privileges';
  END IF;
END $$;

REVOKE ALL ON DATABASE intelibill_dev, intelibill_licensing_dev
  FROM "id-garage-app-dev", "id-garage-migrator-dev";
REVOKE ALL ON DATABASE sankrav_garage_dev FROM PUBLIC, "id-garage-app-dev",
  "id-app-dev", "id-migrator-dev", "id-licensing-app-dev", "id-licensing-migrator-dev";
GRANT CONNECT ON DATABASE sankrav_garage_dev TO "id-garage-app-dev", "id-garage-migrator-dev";

-- Do not remove shared PUBLIC privileges on Retail's behalf. Abort if they defeat isolation.
DO $$ BEGIN
  IF EXISTS (SELECT FROM desired_dev_roles WHERE
      has_database_privilege(role_name, 'intelibill_dev', 'CONNECT') OR
      has_database_privilege(role_name, 'intelibill_licensing_dev', 'CONNECT'))
    OR EXISTS (SELECT FROM pg_roles WHERE rolname IN
      ('id-app-dev','id-migrator-dev','id-licensing-app-dev','id-licensing-migrator-dev')
      AND has_database_privilege(rolname, 'sankrav_garage_dev', 'CONNECT'))
  THEN RAISE EXCEPTION 'Cross-database connect is still allowed'; END IF;
END $$;
COMMIT;

\connect sankrav_garage_dev
BEGIN;
REVOKE ALL ON SCHEMA public FROM PUBLIC, "id-garage-app-dev";
GRANT USAGE ON SCHEMA public TO "id-garage-app-dev";
GRANT CREATE ON DATABASE sankrav_garage_dev TO "id-garage-migrator-dev";
ALTER SCHEMA public OWNER TO "id-garage-migrator-dev";
REVOKE CREATE ON DATABASE sankrav_garage_dev FROM "id-garage-migrator-dev";
-- Start new tables with read/insert only. The reconciliation transaction enables mutable DML.
ALTER DEFAULT PRIVILEGES FOR ROLE "id-garage-migrator-dev" IN SCHEMA public
  GRANT SELECT, INSERT ON TABLES TO "id-garage-app-dev";
ALTER DEFAULT PRIVILEGES FOR ROLE "id-garage-migrator-dev" IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO "id-garage-app-dev";
COMMIT;
