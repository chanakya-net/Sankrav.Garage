# Operating Garage sign-in

## Deployment boundary

Use one disabled-until-activated `garage-web-<environment>` registration per environment. Verify the client redirect at `/api/identity/callback`, logout landing at `/auth/logout-callback`, invitation return key `join`, and both private receiver addresses against the matching Identity registry. Rehearse in the test environment before enabling production. The [local procedure](garage-account-local.md) uses separate certificates, synthetic people and a fresh database.

Mount the five files named in `GarageIdentity:CredentialReferences` read-only. The API reads them by exact name when needed. Mount the Data Protection key directory on private encrypted storage shared across API replicas. A new key ring invalidates outstanding sign-in attempts and queued sign-out capabilities. Pass the original host and HTTPS scheme only from explicitly trusted proxies. Never expose the private listener to the public route. Verify grants with the migration role and confirm the runtime role cannot create objects, bypass RLS or edit audit history.

### Registration assigned by Publisher

With `GarageIdentity:Publisher` set, the API presents its client certificate to Publisher, polls for its registration every two seconds and keeps the credentials in memory only. Never mount the five files as well.

- Before activation `/health` answers normally and sign-in answers 503. Background work retries until a registration arrives. No restart is needed.
- Garage accepts only a `garage-web-*` registration for product `garage` whose issuer, addresses and paths match its own settings. A mismatch looks the same as no registration, so compare both sides first.
- Publisher waits for proof of a real sign-in before it finishes a change. Garage reports it after the first session issued on each new version of the registration. Sign in once after every change.
- The certificate is read at startup. Restart every replica after renewing it, before the old one expires.
- The Data Protection key ring is named after `Workload`. Changing that name invalidates attempts in progress and queued sign-outs.

## Failure and recovery

- Set `GarageIdentity:AdmissionPaused` and restart replicas to pause new sessions. Keep workers, receiver traffic, status checks and sign-out running. A 503 on protected work means retry with the same credentials. On browser or app completion, use the `unavailable` outcome and start a new attempt. Each attempt is single-use.
- Monitor the `Sankrav.Garage.Identity` meter. `garage.identity.pending` is measured every five minutes, so allow for that delay in alerts. Investigate a growing event backlog, an uncertain stream, failed operations or pending terminations. A successful Garage sign-out conservatively reports central termination pending. A crash, timeout or transient failure leaves a durable worker retry. Inspect `identity_terminations.finished_at` or the Account portal for confirmation. Central revocations never enqueue another termination.
- A permanent provider refusal stops automatic retries. Investigate configuration, registration, authorization and the remote receipt. After correcting the cause, an operator can reset `failed=false, due=now()` on the specific failed signal or termination, preserving its identifier and subject. Never mark an unacknowledged operation successful. Identity rate limits take precedence over user retries. An expired or invalid invitation needs a new offer.
- A missing stream position triggers online validation and pauses grants of business authority. A conflicting duplicate or missing snapshot history quarantines the issuer. Sign-ins and session use then fail closed. Never clear quarantine just to restore availability.
- To recover, pause new sign-ins, inspect the offending IDs and positions with the Identity operator and preserve a restricted backup. Verify the revocation sweep covered all links. Reconstruct missing facts from authoritative deliveries and the Account snapshot, including account closure, pending deletion reviews, revoked sessions and contact changes. A snapshot alone cannot prove every historical fact. If the facts cannot be verified, keep the stream blocked. With delivery paused during the repair, lock the stream in a migration-role transaction, replace only confirmed bad inbox data and reset the cursor to the last proven contiguous position. Set `revoked_through=NULL, uncertain=true, quarantined=false` in that transaction. Resume delivery and require the cursor to catch up without conflicts, including redelivery of the disputed batch. Check that affected sessions remain revoked before reopening admission.
- For a fresh development database, rollback means recreating the disposable database from the previous build. For real business data, roll forward and reconcile the stream after any restore. Never re-enable password endpoints.

## Retention

Every five minutes a worker removes expired attempts, applied event history, logout IDs and tombstones. It works in groups of at most 500 per table and repeats, up to 60 times a run, while more remain. `GarageIdentity:RetentionDays` defaults to 37 for inboxes and tombstones. Keep a longer period if restore or replay windows require it. Unapplied events remain available for repair.

The runtime role cannot delete session bindings, termination receipts, invitation audit records or deletion reviews. Schedule [privileged archival cleanup](../../../../scripts/db/archive-identity.sql) only after a verified protected archive exists and restore windows are closed. It deletes at most 500 old bindings and 500 completed receipts per run, and leaves open reviews, incomplete terminations and active sessions alone. The minimum archival age is 100 days to cover the 90-day maximum remembered central lifetime. Review items require a recorded operator decision and business retention approval before separate archival. Do not automate deletion of business history.
