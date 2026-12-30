# Garage Android architecture

The [Android requirements](../SPEC.md) define staff tasks and release acceptance. Use the
[mobile guide](../README.md) for builds and [verification](../verification/README.md) for evidence.

## Ownership and posture

Android owns interaction, accessibility and safe local recovery. Garage owns workshop membership,
permissions, pricing, approvals and billing boundaries. Sankrav Account handles verification and recovery.
Only the Garage API holds the confidential service credentials and accepts private receiver traffic.

Keep one owner for each task above the adaptive layout. A pane disappearing cannot end an edit,
generate a new command or restart capture. Keep focus and the keyboard in a usable region clear of
the hinge. Foldable and accessibility fallback requirements are in §2.2 of the specification.

## Identity and isolation

- Use the system browser. Bind each single-use return to the originating installation and outstanding
  attempt with a private verifier. Validate the exact HTTPS origin, path and attempt. Ignore duplicates,
  unsolicited links and expired returns. Never put codes or verifiers into saved UI state.
- Owner MFA proves a second factor only. Recheck membership separately. Resume creation or selection
  once for the same person, installation and intended workshop after guided verification. Preserve the
  original setup key. Cancellation leaves details editable and an existing workspace intact.
- Serialize token rotation with sign-out and switching. A temporary outage preserves drafts and valid
  credentials. A lost rotation reply requires sign-in. Discard results from any prior workspace, including
  when the same person returns with changed permissions.
- Lock before local cleanup. Clear editable drafts, credentials, previews, notification bindings and grants.
  Count an unconfirmed intake only once. Preserve queued evidence and unresolved commands separately.
  Do not wait for remote revocation before showing sign-in. Keep only an encrypted revocation capability
  for offline cleanup. Retry it when connected and require fresh authentication.
- Protect durable secrets with Android Keystore, authenticated encryption bound to purpose and atomic
  writes. Disable backup and transfer. Keep tokens, signed URLs, raw failures and customer data out of logs.

## Recovery boundaries

| Operation | Recovery after a lost reply |
|---|---|
| Workshop setup | Check membership first. Retain the frozen request for that account even if the check is empty. |
| Intake | Reconcile using the same key and body. Bind staged photos to the real job atomically with retiring the pending intake. |
| Notes and photos | Background retries require the original account, workshop, membership and current access. Check the saved ID and matching content before retiring evidence. |
| Usage, estimates, completion and receipts | Keep the exact encrypted command, bound to operation and target. Only staff may retry. Preserve Stage 1 intake records across upgrades. |
| Delivery or link creation | Refresh status and history. Require reconciliation before another action. |

Reclaim interrupted claims and orphaned files before restoring the session. Keep usable staged input on
a storage failure and request recapture for missing input. A cancelled batch can release only its own claims.
A photo with possible damage waits up to ten minutes for a Yes or No. It is never held after a restart or sign-out, and never
changed once a send may have started, because its ID and digest must stay the same.

Do not publish a photo until both the image and preview are durable. Validate a returning gallery selection
against the original member, role, category and job after reloading access. Discard revoked or mismatched results.

Local network delay permits manual retry. Server cooldowns survive restarts and constrain manual retries too.
A closed job can reconcile an already saved photo. Delivered and cancelled jobs permit authorized notes and
viewing existing photos, but no new uploads or removals. Never let the evidence worker submit other commands.

## Customer communications

Preserve the customer's consent and intended number. Reuse the message ID after an uncertain send.
Keep messages out of the offline queue. Changes to contact details cannot rewrite historical intake.

After confirmed intake, wait for active uploads and preserve the selected photo order and language.
While Documents stays open, allow the first receipt and link once per job. WhatsApp may deliver both
when enabled and email is absent. Require review for missing or changed email where needed. Never launch
the share sheet automatically. Keep customer URLs in memory. Remove private PDFs and revoke narrow viewer
grants on sign-out or workshop change. Clear abandoned copies at startup.

## Push and alerts

Stage 3 requirement S3-05 applies to server dispatch. Send only committed alerts, rechecking membership,
assignment and the session family. Isolate workshops and prevent duplicate sends. The accepted trade-off
is that a crash after claiming a send can lose a push. The alert list remains authoritative.

Use a separate random binding per active workspace. Ordinary token rotation may keep it. A change of person,
workshop, membership or role invalidates it. Late registration or cleanup cannot affect a new binding.
A forgotten binding may receive a redundant deletion on the original account's next sign-out.

Without configuration or consent, avoid initializing Firebase and refresh alerts in the foreground.
Check the binding and freshly authorized unread alert before showing a generic notification. Recheck on tap,
including after process death. Do not discard an unsaved edit or mark an inaccessible alert read.
