\set ON_ERROR_STOP on
BEGIN READ ONLY;
DO $$ BEGIN
  IF current_user <> 'garage_app' THEN RAISE EXCEPTION 'Connect as Garage runtime'; END IF;
  IF EXISTS (SELECT FROM public.workshops) THEN RAISE EXCEPTION 'Unscoped workshop data visible'; END IF;
END $$;
\ir check-dev-privileges.sql
ROLLBACK;
