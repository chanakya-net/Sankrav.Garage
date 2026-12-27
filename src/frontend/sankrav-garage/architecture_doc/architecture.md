# Sankrav Garage frontend decisions

[Setup and checks](../README.md) · [Backend architecture](../../../backend/sankrav-garage/architecture_doc/architecture.md)

## Shared workshop phones

Workshop data belongs to a person and a workshop. Test with two users, two tabs and a slow connection.
Switch workshops during a save and while a confirmation is open. Neither a late response nor a stale confirmation
may change the new screen or send a change to the wrong job.

Sign out while offline, then reconnect. Confirm no previous session, form or staged intake photo reappears.
Warn about unsent work before sign-out. Preserve queued photos and notes for existing jobs only for their
original user and workshop. Verify a background refresh cannot resurrect the signed-out session.
Refresh credentials are single-use, so tabs and background uploads must coordinate refreshes.

Distinguish a refused login from an Identity outage. Preserve drafts and queued work during an outage.
Retry reads only within the same session and workshop. Leave retries of writes to the operation that owns
the request key.

## Account and customer boundaries

- Keep confidential registration credentials and provider codes in the API. Membership and Owner verification
  are independent. Never treat an invitation or a completed second factor as a workshop role.
- An Owner action may resume only once, in the initiating tab, for the same verified person and unchanged
  membership. A saved draft alone must never authorize creation. Test cancellation, expired verification and
  a membership granted while the challenge is open.
- Keep invitations, callbacks, API responses, signed photo links and customer pages outside service-worker
  caches. Test after a worker upgrade and with the network disconnected. Preserve the API's document and
  approval security headers. Never put token-bearing URLs in diagnostics.
- Check approval links opened from an email app on a signed-in staff phone. Staff must be unable to approve
  their own work as the customer. A Strict cookie can miss that first cross-site navigation.
- Test the Android return path both with and without the app installed. Browser fallback must discard the
  fragment and must never install the app's session.

## Jobs, evidence and delivery

- Rehearse a lost response during intake, then retry identical details. Expect one job and one photo set.
  Keep staged photos local until the server confirms creation. Discard them on a vehicle change.
- Test two people editing the same job. Show both versions before reapplying changes. Use the workshop's
  time zone even if the phone is elsewhere. Check money rounding against the shared contract fixtures.
- Check a fresh camera shot, an old gallery photo and an undated import. Never label old or undated imports
  with the phone's current location. Refusing location must still allow capture. Strip embedded metadata
  and verify the uploaded bytes against the evidence digest.
- Test uploads with restricted storage, interrupted connectivity and a closed app. Warn when data will be
  lost on close or the browser must stay open. Confirm one delivery after reconnecting.
- Keep the intake receipt distinct from an invoice. Share only the link after confirming the intended
  recipient and code channel. Warn that revocation cannot recall downloaded copies.
- Change a line while an estimate is awaiting approval. Staff must replace the obsolete estimate before
  collecting or resending approval. Test with prices hidden and verify the same restriction at the API.
  Require explicit confirmation for declined work and an explanation for any change to the approved total.
