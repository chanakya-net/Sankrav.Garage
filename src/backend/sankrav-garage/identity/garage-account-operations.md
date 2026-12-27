# Operating Garage sign-in

## Deployment boundary

Use one disabled-until-activated `garage-web-<environment>` registration per environment. Verify the client redirect at `/api/identity/callback`, logout landing at `/auth/logout-callback`, invitation return key `join`, and both private receiver addresses against the matching Identity registry. Rehearse in the test environment before enabling production. The [local procedure](garage-account-local.md) uses separate certificates, synthetic people and a fresh database.

Set the exact issuer, public and receiver origins, client ID and channel return links. Trust forwarding headers
only from known proxies. In Dev, use a dedicated HTTPS hostname for the two signed deliveries. Never expose
the listener itself. Agree production routing with the owner. Mount the five credential files read-only unless
using Publisher. Preserve the encrypted Data Protection key directory across replicas and restarts to protect
pending attempts and queued sign-outs. Verify the runtime role cannot create objects, bypass RLS or edit history.

### Registration assigned by Publisher

Set `GarageIdentity:Publisher` to the HTTPS origin and configure `Workload`, `ClientCertificate` and
`ClientPrivateKey` with the registered name and absolute PEM paths. Do not mount static credentials too.
A workload rename invalidates pending attempts and sign-outs. Restart all replicas after correcting local
settings or renewing certificates, before the old certificate expires. If health succeeds but admission is
unavailable, compare registration, origins and paths with Publisher. Complete a real sign-in after every activation.

## Failure and recovery

- Set `GarageIdentity:AdmissionPaused=true` and restart replicas to pause new sessions. Keep revocations,
  workers and sign-out running. Retry protected work after the specified delay. Restart single-use browser
  or app attempts after an unavailable outcome.
- Watch `Sankrav.Garage.Identity` and allow five minutes for backlog metrics. Follow
  [Identity delivery operations](../../../../README.md#identity-delivery-operations) for parked signals.
- Investigate permanent refusals separately with Identity. Check credentials, registration, authorization
  and the remote receipt before any replay. Respect provider delays. Replace expired or invalid invitations.
- Check central termination through `identity_terminations.finished_at` or Account. Leave transient retries
  to the worker. For a confirmed failed termination only, correct the cause and reschedule the unfinished
  row identified by issuer, subject and session. Clear its failure flag and set a due time respecting any
  provider delay. Never mark a missing receipt successful.
- Keep admission blocked when stream history is uncertain. Never clear quarantine just to restore service.
- To recover, pause new sign-ins, inspect the offending IDs and positions with the Identity operator and preserve a restricted backup. Verify the revocation sweep covered all links. Reconstruct missing facts from authoritative deliveries and the Account snapshot, including account closure, pending deletion reviews, revoked sessions and contact changes. A snapshot alone cannot prove every historical fact. If the facts cannot be verified, keep the stream blocked. With delivery paused during the repair, lock the stream in a migration-role transaction, replace only confirmed bad inbox data and reset the cursor to the last proven contiguous position. Set `revoked_through=NULL, uncertain=true, quarantined=false` in that transaction. Resume delivery and require the cursor to catch up without conflicts, including redelivery of the disputed batch. Check that affected sessions remain revoked before reopening admission.
- For a fresh development database, rollback means recreating the disposable database from the previous build. For real business data, roll forward and reconcile the stream after any restore. Never re-enable password endpoints.

## Retention

Set `GarageIdentity:RetentionDays` to cover replay and restore windows. Preserve unapplied events.
Run [privileged archival cleanup](../../../../scripts/db/archive-identity.sql) only after verifying the protected archive
and closing restore windows. Keep at least 100 days to cover the 90-day remembered session lifetime. Archive
reviews separately after a recorded operator decision and business retention approval. Never automate deletion
of business history.
