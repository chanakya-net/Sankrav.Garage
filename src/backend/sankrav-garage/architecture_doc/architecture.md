# Sankrav Garage Backend — Architecture

Scope: `src/backend/sankrav-garage/`. Commands and local setup: [README](../README.md). Frontend peer: [Frontend Architecture](../../../frontend/sankrav-garage/architecture_doc/architecture.md).

## Dependency Boundaries

Keep Garage usable without Retail or Licensing. Isolate workshop authorization even when an upstream service sees one product.

## Required Host Wiring

Never log customer contacts, access codes, bearer links, provider proofs or device tokens. Apply the same redaction to
telemetry, SQL and exception details. Trust only the immediate proxies. Count forwarding hops carefully because
rate limits depend on the visitor's address. Dev uses one hop. Adjust the limit if another trusted proxy is added.

## Staff sign-in and lifecycle

Email addresses can move between accounts. Link by exact issuer and subject. A successful invitation proves control
of the destination but supplies no profile, so require ordinary sign-in afterwards. Keep Identity codes in the API.
Tie browser returns to the originating tab and Android returns to the initiating installation to prevent interception.
Revoke an entire refresh family on reuse even if the caller disconnects.

### Guided Owner verification

Owner authority requires both current membership and immutable TOTP or recovery MFA evidence. Refresh cannot
upgrade that proof. Resume a pending action once for the same user only. Preserve the workshop creation key
through reauthentication and retries so a lost response cannot create a second workshop.

## Persistence, RLS, and Lock Ordering

Use transaction-local tenant settings so pooled connections cannot inherit access. Foreign-key checks bypass RLS,
so include workshop identity in child references. Workshop creation keys need user scope because no workshop exists yet.
Keep the row-lock interceptor a singleton so EF can reuse its internal service provider. Verify the restricted role
before starting workers. Keep network calls outside database locks.

Preserve these orders across writers to avoid deadlocks and prevent races with revocation and completion.

- Account mutations take the issuer stream lock before subject, link, staff and session locks. Receivers take the exclusive stream lock. Network calls run outside these locks.
- Member role change / removal (last-owner guard): `workshops` (`FOR UPDATE`) → `workshop_members` (`FOR UPDATE`) → set-based `staff_sessions` revocation.
- Invitation acceptance: `staff_invitations` (`FOR UPDATE`) → `staff_users` → `workshop_members` → `staff_sessions`.
- Push registration: `workshop_members` (`FOR SHARE`) → `staff_sessions` (`FOR SHARE`) → advisory locks on the installation and the token hash (ascending key order) → `device_push_tokens` (delete earlier rows, insert). Sign-out, refresh reuse, Account revocation, member removal and role change change the session or member row first and then delete bindings, so they wait for an in-flight registration and then remove what it made.
- Create workshop: `workshop_creation_keys` (claim insert) → insert `workshops` / `workshop_members` / `staff_sessions`. A replay locks `workshops` then `workshop_members` with `FOR SHARE` before inserting a fresh session. This follows the lock order for removal and role changes.
- Open job: `request_keys` (claim insert) → `job_number_counters` (upsert, held to commit) → insert `jobs` / `job_intakes` / `job_events`.
- Revisioned job change (intake, status, assignment): `jobs` (`FOR NO KEY UPDATE`) → revision check → `job_intakes` → insert `job_events`.
- Notes and photo writes use the brief lock timeout and take a shared lock on the job before changing evidence. Concurrent evidence writes can proceed together. Completion waits for them and new writes recheck status under the lock.
- Create document version: copy chosen job photos to `documents/...` **outside any DB transaction** → `request_keys` (claim insert) → `jobs` (`FOR NO KEY UPDATE`) → revision check → insert `document_versions` / `document_photos`.
- Work writes (lines, work entries, staff approval, estimate, completion, delivery): `request_keys` (claim, estimate and completion only) → `jobs` (`FOR NO KEY UPDATE`) → revision check → `job_lines` / inserts → `job_events`. Approval request and public answer paths take `jobs` first, then `approval_requests` (`FOR UPDATE`); the public identity check takes `jobs` `FOR SHARE` first, so it cannot race completion.
- Share link mutations (`CreateLink`, `ResendAccessCode`, `RevokeLink`, `OpenPublicLink`, `RecordCodeEmailResult`, `ShortenLinksOnJobDelivered`): `jobs` (`FOR SHARE`, only on `CreateLink` saving the email to the customer; a Work complete job refuses that with `409 Job.Closed`, a link alone is still allowed) → `document_links` (`FOR UPDATE`; `CreateLink` inserts its new row instead) → `customers` (`FOR NO KEY UPDATE`, only on `CreateLink`) / `document_view_sessions` (`DELETE`) → `job_events`.

## Job Book (Stage 2)

Preserve intake snapshots even when contact or ownership changes. The opening estimate is a historical reference.
Exclude it from approval and billing totals. Keep old requests replayable without a new estimate. Jobs span days.
Confirm the seven-day ageing threshold with the pilot workshop.

## Photos (Stage 3)

Treat device time and coordinates as reported evidence. Keep metadata out of shared images. Store blobs outside
transactions and use create-only writes so retries cannot overwrite evidence. Count storage changes with the photo
row in one transaction. Concurrent uploads can exceed the nominal cap. Avoid treating it as a hard quota.

Full-container orphan scans suit the pilot. At scale, set blob index tags at upload and clear them after the row
commits. Respect workshop isolation during cleanup. Purge location with the photo and mark it purged before deleting
blobs so cleanup can recover interrupted deletions. Preserve open jobs and the audit trail.

## Shared Documents (Stage 4)

Freeze independent copies of selected photos so deletion cannot alter an issued document. Explicitly allow only
customer-safe content. Exclude internal notes, GPS, unselected images, staff contacts, costs and margins.
Keep public pages free of third-party scripts, caches and referrer leakage. Use a neutral response for inaccessible
links to prevent enumeration. Keep the access-code HMAC key outside the database.

Review QuestPDF commercial licensing if annual gross revenue exceeds USD 1 million. Keep the embedded Noto fonts
and their SIL OFL notices for Indian scripts.

## Estimates, Work and Handover (Stage 5)

Round once per line in paise before summing so phone and server agree. Keep previously approved removals in the
completion comparison to expose differences. Count only still-covered lines in a new estimate's prior approvals.
Preserve history through corrective entries. Never complete work used beyond approval.

Hiding prices must also prevent indirect disclosure in history, favourites and PDFs. Mechanics still need to
choose favourites without overwriting prices or replacing a live adviser approval link. A staff IP comparison
cannot be relied on because staff IPs are not retained.

## Push Notifications (Stage 3 · S3-05)

Committed alerts already provide a durable record, avoiding a second outbox. Prefer a missed wake-up over
resending an interrupted claim whose outcome is unknown. A reassignment can occur after the final permission
check, so send opaque IDs only and authorize the subsequent read. Tie deletes to the original binding so a
delayed sign-out cannot erase a new registration. Check project credentials before treating an FCM 404 as
a stale token. Include delivery records in retention planning.

## Customer Messages

Garage owns workshop isolation, consent and recipient choice. Never trust a client-supplied destination.
Keep publishing credentials separate from read access. Retry uncertain submissions with unchanged content
and ID. Preserve the consent reference and never treat missing status as permission for a new send.

Plaintext access codes must stay out of durable queues. A restart can lose a pending code. Check the delivery
status before staff resend. A late WhatsApp confirmation after email fallback can deliver the same code twice.
See the [operator checklist](../messaging/garage-messaging-handoff.md) for approved templates and rollback.
