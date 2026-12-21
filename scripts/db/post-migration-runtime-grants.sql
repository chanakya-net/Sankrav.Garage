\set ON_ERROR_STOP on
BEGIN;
DO $$ BEGIN
  IF current_user <> 'id-garage-migrator-dev' OR current_database() <> 'sankrav_garage_dev'
  THEN RAISE EXCEPTION 'Unexpected migration role or database'; END IF;
END $$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE CREATE ON SCHEMA public FROM "id-garage-app-dev";
GRANT USAGE ON SCHEMA public TO "id-garage-app-dev";

GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO "id-garage-app-dev";
REVOKE INSERT, UPDATE, DELETE ON TABLE "__EFMigrationsHistory" FROM "id-garage-app-dev";
GRANT SELECT ON TABLE "__EFMigrationsHistory" TO "id-garage-app-dev";
REVOKE UPDATE, DELETE ON TABLE document_versions, document_photos FROM "id-garage-app-dev";
-- Frozen work records: estimate lines, customer answers and work entries are never changed or removed.
-- The customer change log (who changed a name, phone or email) is an audit trail and is insert-only too.
REVOKE UPDATE, DELETE ON TABLE estimate_lines, approvals, approval_lines, work_entries, customer_changes FROM "id-garage-app-dev";
-- Create-workshop request keys are claimed once and never changed; a replay only reads them.
REVOKE UPDATE, DELETE ON TABLE workshop_creation_keys FROM "id-garage-app-dev";

REVOKE DELETE ON identity_links, identity_streams, identity_signals, identity_terminations, identity_lease FROM "id-garage-app-dev";
REVOKE UPDATE, DELETE ON identity_reviews, identity_join_audit, identity_bindings FROM "id-garage-app-dev";
REVOKE UPDATE ON identity_logout_inbox FROM "id-garage-app-dev";

GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO "id-garage-app-dev";

\ir check-dev-privileges.sql
COMMIT;
