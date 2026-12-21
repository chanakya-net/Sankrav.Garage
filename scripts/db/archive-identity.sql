-- Run only after verified archival, as a maintenance role with access to all staff_sessions.
-- PostgreSQL will refuse the query if row security would hide any sessions.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL row_security=off;
DELETE FROM identity_terminations
WHERE ctid IN (
  SELECT ctid FROM identity_terminations
  WHERE finished_at < now() - interval '100 days' AND NOT failed AND due IS NULL
  ORDER BY finished_at LIMIT 500 FOR UPDATE SKIP LOCKED
);
DELETE FROM identity_bindings
WHERE ctid IN (
  SELECT b.ctid FROM identity_bindings b
  WHERE b.recorded_at < now() - interval '100 days'
    AND NOT EXISTS (SELECT FROM staff_sessions s WHERE s.provider_sid=b.sid
      AND s.revoked_at IS NULL AND s.consumed_at IS NULL AND s.expires_at>now())
    AND NOT EXISTS (SELECT FROM identity_terminations t WHERE t.sid=b.sid AND t.issuer=b.issuer)
  ORDER BY b.recorded_at LIMIT 500 FOR UPDATE SKIP LOCKED
);
COMMIT;
