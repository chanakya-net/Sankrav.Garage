\set ON_ERROR_STOP on
BEGIN;
UPDATE identity_signals SET background_attempts=0, failed=false, due=greatest(now(),retry_after)
WHERE id=:'signal_id'::uuid AND failed AND background_attempts>=12
RETURNING id \gset resumed_
COMMIT;
