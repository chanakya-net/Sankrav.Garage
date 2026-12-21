-- Local PostgreSQL role separation for Sankrav.Garage
-- Usage:
--   psql -v ON_ERROR_STOP=1 -v stage=bootstrap -v runtime_password='...' -f scripts/db/local-garage-role.sql
--   psql -v ON_ERROR_STOP=1 -v stage=grants -f scripts/db/local-garage-role.sql

\if :{?stage}
\else
  \set stage 'grants'
\endif

SELECT :'stage' = 'bootstrap' AS is_bootstrap, :'stage' = 'grants' AS is_grants \gset

\if :is_bootstrap
\o /dev/null
SELECT set_config('garage.runtime_password', :'runtime_password', false);
\o
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'garage_app') THEN
        EXECUTE format(
            'CREATE ROLE garage_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOREPLICATION NOINHERIT PASSWORD %L',
            current_setting('garage.runtime_password'));
    END IF;
END
$$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE ALL ON DATABASE sankrav_garage FROM PUBLIC;
GRANT CONNECT ON DATABASE sankrav_garage TO garage_app;
\endif

\if :is_grants
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE CREATE ON SCHEMA public FROM garage_app;
GRANT USAGE ON SCHEMA public TO garage_app;

GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO garage_app;
REVOKE INSERT, UPDATE, DELETE ON TABLE "__EFMigrationsHistory" FROM garage_app;
GRANT SELECT ON TABLE "__EFMigrationsHistory" TO garage_app;
REVOKE UPDATE, DELETE ON TABLE document_versions, document_photos FROM garage_app;
-- Frozen work records: estimate lines, customer answers and work entries are never changed or removed.
-- The customer change log (who changed a name, phone or email) is an audit trail and is insert-only too.
REVOKE UPDATE, DELETE ON TABLE estimate_lines, approvals, approval_lines, work_entries, customer_changes FROM garage_app;
-- Create-workshop request keys are claimed once and never changed; a replay only reads them.
REVOKE UPDATE, DELETE ON TABLE workshop_creation_keys FROM garage_app;

REVOKE DELETE ON identity_links, identity_streams, identity_signals, identity_terminations, identity_lease FROM garage_app;
REVOKE UPDATE, DELETE ON identity_reviews, identity_join_audit, identity_bindings FROM garage_app;
REVOKE UPDATE ON identity_logout_inbox FROM garage_app;

GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO garage_app;

ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO garage_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO garage_app;
\endif
