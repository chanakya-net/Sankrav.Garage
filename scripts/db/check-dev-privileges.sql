DO $$
DECLARE
  runtime CONSTANT name := 'garage_app';
  frozen text;
BEGIN
  IF current_database() <> 'sankrav_garage'
    OR NOT EXISTS (SELECT FROM pg_roles WHERE rolname = runtime AND rolcanlogin AND NOT
      (rolsuper OR rolcreatedb OR rolcreaterole OR rolbypassrls OR rolreplication))
    OR has_schema_privilege(runtime, 'public', 'CREATE')
    OR has_database_privilege(runtime, current_database(), 'CREATE,TEMPORARY')
    -- Every other application's database on the shared server, whatever its name.
    OR EXISTS (SELECT FROM pg_database WHERE datallowconn AND NOT datistemplate
      AND datname NOT IN (current_database(), 'postgres', 'azure_maintenance', 'azure_sys')
      AND has_database_privilege(runtime, oid, 'CONNECT'))
    OR EXISTS (SELECT FROM pg_tables WHERE schemaname='public' AND tableowner=runtime)
    OR EXISTS (SELECT FROM pg_auth_members WHERE member=to_regrole(quote_ident(runtime)))
  THEN RAISE EXCEPTION 'Runtime role is not isolated'; END IF;

  IF NOT has_table_privilege(runtime, 'public."__EFMigrationsHistory"', 'SELECT')
    OR has_table_privilege(runtime, 'public."__EFMigrationsHistory"', 'INSERT,UPDATE,DELETE,TRUNCATE')
  THEN RAISE EXCEPTION 'Unsafe migration history privileges'; END IF;

  IF EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
    WHERE n.nspname='public' AND relkind IN ('r','p')
    AND relname NOT IN ('__EFMigrationsHistory','staff_users','identity_links','identity_streams',
      'identity_bindings','identity_attempts','identity_app_attempts','identity_event_inbox','identity_logout_inbox',
      'identity_tombstones','identity_signals','identity_terminations','identity_reviews','identity_join_audit','identity_lease',
      'rate_limit_buckets','message_templates')
    AND (NOT relrowsecurity OR NOT relforcerowsecurity OR NOT EXISTS
      (SELECT FROM pg_policy WHERE polrelid=c.oid)))
  THEN RAISE EXCEPTION 'Missing tenant isolation'; END IF;

  IF has_table_privilege(runtime, 'identity_logout_inbox', 'UPDATE')
    OR EXISTS (SELECT FROM unnest(ARRAY['identity_links','identity_streams','identity_signals',
      'identity_terminations','identity_lease']) t WHERE has_table_privilege(runtime,t,'DELETE,TRUNCATE'))
  THEN RAISE EXCEPTION 'Unsafe identity privileges'; END IF;

  FOREACH frozen IN ARRAY ARRAY['document_versions','document_photos','estimate_lines','approvals',
      'approval_lines','work_entries','customer_changes','workshop_creation_keys','identity_reviews','identity_join_audit','identity_bindings'] LOOP
    IF NOT has_table_privilege(runtime, frozen, 'SELECT') OR NOT has_table_privilege(runtime, frozen, 'INSERT')
      OR has_table_privilege(runtime, frozen, 'UPDATE,DELETE,TRUNCATE')
      OR EXISTS (SELECT FROM pg_policy WHERE polrelid=frozen::regclass AND polcmd NOT IN ('r','a'))
    THEN RAISE EXCEPTION 'Unsafe frozen table privileges on %', frozen; END IF;
  END LOOP;
END $$;
