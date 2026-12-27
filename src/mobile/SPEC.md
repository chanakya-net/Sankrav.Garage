# Sankrav Garage Android requirements

These are design and acceptance requirements. See [verification](verification/README.md) for recorded results and
the [architecture guide](architecture_doc/architecture.md) for decisions about security and recovery.
The section and screen numbers preserve existing references.

## 1. Scope

Garage is a standalone Android job book for workshop staff. A job can span days. The server owns access,
workshop policy, prices, approval coverage and handover. Customer documents, invitations and approvals open
in a browser. Staff can draft intake and queue evidence offline. Opening a job, changing work, recording a
decision, issuing documents and delivering the vehicle require a live response or explicit reconciliation.

## 2. Design

Keep primary actions in thumb reach on a compact phone. Use native Android controls, sentence case, tabular
numbers and the shared palettes. Check light and dark contrast, all nine languages and 2× text. Support
system Back and reserve interrupting confirmations for actions with consequences.

### 2.2 Foldable and adaptive layouts

- Keep the active job, draft, selection, cursor, open sheets, capture step and operation IDs in one lifecycle-aware state owner per flow above the adaptive layout. Folding, rotation, keyboard changes, resizing and locale changes must never submit a command, restart capture or issue a new operation ID. After process death restore only durable authorized state. Never save passwords, OTPs or invitation tokens in saved UI state.
- **Resolve physical folds first.** Exclude the hinge and 8 dp on each side. If either region is below 320 dp along the split axis, height is below 420 dp, font scale exceeds 1.65× or controls do not fit, use one scrollable usable region clear of the hinge. Keep the focused input above the IME.
- **Book mode** uses the two available regions for list and detail. **Tabletop mode** puts camera preview or the image above the hinge and controls below. Forms and lists use the focused region when space is tight.
- **Flat windows** use a single pane with bottom navigation below 840 dp or on accessibility fallback. Otherwise reserve rail width first, then allocate 360–420 dp to the Job Book and at least 320 dp to detail. Collapse to one pane if these cannot fit. Staff categories and editor use the same space check.

## 3. Access

### 3.1 Workshop roles

These are ceilings. Apply the latest server permissions even if they remove an action normally available to a role.
- Desk staff (Owner, Manager, Adviser) handle intake, assignment, customers, favourites, phone, in-person or message
  decisions, documents and delivery. Only Owners manage staff and policy. Protect the last Owner.
- Mechanics see assigned jobs only, including search and alert destinations. Permit recording use, notes,
  photos and line changes only within current access. Price visibility, price editing and sending for approval
  require separate permission. Mechanics can list documents but cannot open, issue or share them.
- Only Owners and Managers see server-reported ageing or reopen completed work. Redact hidden prices
  throughout history, favourites and documents. Remove private content on loss of access.

### 3.2 Phone security

1. Protect screenshots and Recents. Only an explicitly opted-in local debug build may opt out.
2. Keep access tokens in memory and remembered credentials in encrypted, device-bound storage.
3. **Single-use refresh token rotation.** Serialize foreground, worker and switch requests. Recheck the exact
   account, membership, role and generation. Record a pending exchange before consuming a durable token.
   Persist the verified successor before granting access. Require sign-in on ambiguous rotation. A consumed
   token can revoke the whole family. Never recursively refresh.
4. Sign-out must count only this person's pending work across workshops. Lock immediately and finish local
   cleanup before permitting another sign-in. Keep unresolved submissions private to their original owner.
5. A switch requires server confirmation. Invalidate previous work and reject stale replies or notifications.
6. Exclude private data from backup and device transfer. Require HTTPS outside local development loopback.

## 4. Evidence, alerts and sharing

### 4.2 Durable evidence

Keep drafts separate from unresolved commands. Only notes and photos qualify for background submission.
An intake photo stays local until the confirmed job owns it. Preserve evidence through interrupted writes.

### 4.3 Capture

Offer skippable prompts for fuel gauge, front, right, back, left and damage. Preserve the step on permission
denial or interruption. Allow gallery selection without full-library access. Record the source of time and
location. Prefer embedded coordinates. Use current location only for new captures or a trustworthy gallery
timestamp within ten minutes. Allow approximate or absent location. Strip private metadata before upload.

### 4.4 Outbox

Recheck authorization before every send. Never switch workshops to drain a queue. Recover interrupted work
without duplicating evidence. A blocked upload needs restored access and explicit retry by its original member.

### 4.5 Alerts

Treat push as an optional hint. Refresh in the foreground when push is unavailable. A signed-in person may
open only an alert they can still see. Recheck job access and keep unsaved edits intact.

### 4.6 Documents, native PDF and share sheet

Mark the intake receipt “This is not an invoice”. Freeze revisions, language and photo order. Grant temporary
read access only to the selected viewer or printer. Never put PDFs in public Downloads. Keep share URLs in
memory. Share the link alone through the chooser. For email verification, explain that the customer also
needs the emailed code. Record actual copies and chosen targets only. Neither proves delivery.

### 4.7 Deep links and intents

Claim only the configured HTTPS host's `/app-return/android` and `/app-open/android`. Verify domain association
with the release signing certificate. Consume a validated cold or warm return once. Keep notification taps
separate. Stage 3 S3-05 requires a committed, recipient-authorized alert. A push carries only opaque IDs.
Recheck the current binding and alert on tap. Open the dialler without making a call and open Maps only on an explicit request.

## 5. Staff tasks

### Screen 7. Job Book

Use workshop notation for job numbers. Show job 8 as #8.

Start in the active workshop's live Job Book. Include completed work awaiting delivery. Search by job,
registration, customer or phone. Distinguish an empty workshop from no matches or no assignments.
Prompt staff to narrow capped results. Use workshop time for due dates. Keep the job identity visible
while scrolling. New job guides staff through vehicle, details, optional photos and a rough estimate.
The rough estimate has no effect on approvals or billing.

### Screen 12. Work and handover

- Use exact paise, round line totals half away from zero, then sum. Blank differs from zero. Require positive
  planned and used quantities. Corrections need a reason and cannot produce negative cumulative use.
  Retain lines with use history even when fully corrected.
- Explain why each requested line is needed and the impact of declining it. Explicitly confirming use on a
  declined line does not approve it. Preserve who decided, how and which lines were covered.
- Resolve missing approvals and explain differences between actual and approved totals before completion.
  Work complete locks edits and suspends pending decisions. Reopen to change the bill. Only a confirmed
  delivery closes the job, cancels waiting approvals and applies any earlier link deletion date.

### Screen 13. Documents

Preview and freeze a version before sharing. Keep pending PDFs distinct from failed ones. Show masked
recipient, code delivery, expiry and lock recovery. Ended states outrank a lock. Check a link is live
before resend or revoke. Warn that revocation cannot recall downloads.

## 6. Critical flows

1. **Cold start.** Load appearance and complete interrupted logout cleanup. For an eligible remembered session, check the pending marker, rotate once under §3.2 and verify identity through `GET /api/auth/me`. Otherwise require sign-in. Resolve a pending sign-in, setup or selection before loading workshop data.
2. **Switch workshop.** Pause the outgoing scope, invalidate its views, serialize a target-workshop refresh, commit the validated successor according to remember preference, then reload permissions, alerts and eligible work. Reject old callbacks.
3. **Sign out.** Count across workshops and confirm draft loss. Lock immediately, isolate pending records, complete local cleanup, then attempt scoped remote revocation as in §3.2. Test sign-out during rotation and compression.
4. **Intake.** Persist the draft, freeze the online submission and send once. On uncertain outcome reconcile with the same key and payload. Handle 201 and 200 replay identically. Open guided capture once.
5. **Concurrent edit.** On `409 Job.RevisionConflict`, compare against the returned record or reload it. Keep theirs or review and merge only edited fields using the current revision. Repeat on another conflict.
6. **Capture.** Reserve PREPARING, extract evidence and compress, atomically finalize both files, mark WAITING and schedule a scoped worker. Claim, authorize, send exact multipart data, verify the saved ID and clean up. Recover interrupted boundaries under §§4.2–4.4.
7. **Estimate and decision.** Freeze the estimate and read the returned document and work. Branch to either email request and customer web decision, or a staff-recorded decision submitted online. The latter requires no subsequent customer web answer. Refresh the server’s coverage and alert state.
8. **Handover.** Record use by entryId. Save completion by requestKey, resolve uncovered lines and differences, then deliver against the latest revision. Refresh the closed job and frozen documents.
9. **Notification.** Dispatch a recipient-bound hint after alert commit. Verify the current binding and fetch server alerts before rendering. Revalidate on tap, mark read and open Work only if still authorized.

## 7. Request safety

### 7.1 Transport

Use one-shot commands without automatic redirects, connection retries or an HTTP disk cache.
Only approved HTTPS photo origins may receive signed image requests. Never attach an API bearer to them.
Validate response identity and type before confirming a change. Treat an empty success as empty.
Include the complete exchange in the deadline and allow longer for document and photo transfers.

### 7.2 Idempotency

Freeze the original body and unique key before first send. Review ambiguous outcomes against the server.
Retry the same operation with the same key, target, language, revision and input. A new intentional use
after success gets a new key even for identical quantities. Never replay an unkeyed change automatically.

### 7.3 Error handling

Localize safe errors with a generic fallback. Keep raw responses, traces and credentials private. Respect
server cooldowns. Distinguish temporary service failure from invalid credentials. On revision conflicts,
reload current work, preserve unrelated changes and ask before reapplying only edited fields.

## 8. Acceptance

### 8.4 Test discovery

Keep class and file names aligned and use stable, unique test method identifiers. Update and test the report
verifier before introducing generated names, skips or parameterized tests.

### 8.5 Release acceptance scenarios

Run connected UI tests and measured benchmarks separately from build and JVM checks. Record device, app variant, test result and benchmark measurements. Include a physical foldable and builds with and without Firebase.

1. Remove a mechanic’s assignment during viewing and uploading. Verify restricted UI clears and the original uploader cannot silently change.
2. Race two 401 reads, a worker and workshop switch. Verify each token is consumed at most once and no stale state appears.
3. Sign out during preparation with work across two workshops. Sign another member into the same phone. Deliver a delayed push, compression result and unregister request. Verify isolation and correct counts.
4. Drop replies after committing jobs, notes, photos, receipts, estimates, completions and entries. Assert one operation on retry and two entries for two intentional identical uses. Verify 204 responses, nested work, multipart evidence, photo order and query names against Garage.
5. Advance a job through multiple revisions. Verify unrelated fields survive reapplication and blocked line IDs match the server. Cover declined use, nothing charged and stale completion.
6. Kill the process at each file, Room, claim, scheduling and cleanup boundary. Restore with and without a remembered session. Verify no stuck claims, leaked files, duplicate uploads or skipped server cooldowns.
7. Fold, rotate, resize, change locale and apply 2× text during intake, capture, approval and sharing. Verify focus, visible controls, state and zero duplicate submissions. Check localized errors in all nine languages.
8. Exercise invitation verification, denied camera and location permissions, PDF pending, uncertain link creation, canceled sharing and failed code email. Verify recipient isolation, revocation and deduplication in backend tests and alert refresh without push.
9. Verify unverified-email recovery, cold and warm app returns, workshop selection without an active membership, ageing-only full profile updates, post-closure notes, rejection of new photo uploads and removal, continued access to saved photos, and conflicting note IDs. Confirm a work conflict reloads the work DTO even when current is present.
10. Test missing estimate reasons, negative corrections, removal with recorded use, resend and cancellation permissions, rejection of a changed bill number at delivery and links with and without deletion policies. Confirm expected document versions and filenames.
11. Run the release checks in both Firebase modes. Confirm polling fallback, job reassignment before dispatch, role changes, tenant isolation, deterministic locks, expected test discovery, localized interpolation and minified startup.

## 9. Android implementation stages

- Stage 1 covers secure entry, shop selection, intake and history. An adviser can open one job despite a lost reply.
- [Stage 2](verification/stage-02.md) covers evidence and handover from offline capture through approved work and delivery.
- [Stage 3](verification/stage-03.md) covers documents, staff, alerts and release checks. See S3-01 through S3-07
  for recorded evidence and outstanding hardware checks.
