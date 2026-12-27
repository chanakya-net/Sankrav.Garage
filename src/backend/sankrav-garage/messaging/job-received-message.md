# Job received message

Use the [operator checklist](garage-messaging-handoff.md#operator-checks) before sending. Test the Intake
button on web and Android with an allowlisted number. Change the destination after opening the screen and
confirm staff must review it again. Check workshop isolation and have native speakers review localized staff
wording. Customer messages remain English. Treat “Not confirmed” as a possible send. Only retry a confirmed failure.

## Customer consent

On 25 December 2026 the owner chose a default-on staff switch and no expiry. The owner accepted the risk
that this does not establish affirmative customer opt-in. Ask explicitly before saving, including edits to
customers with no previous answer. Record refusals and obtain new permission when a number changes.
Never describe the staff switch as a customer action.

Check consent in an environment that enforces it. MetaTest bypasses consent and refuses registrations.
Confirm the deployed Messages policy supports long consent through `Utility__Rules__ConsentUntilEndDate`.
The 100-year end date represents the owner's no-expiry decision. Check beyond 30 days too.

Match `Messaging:ConsentNotice` with the Messages notice. Changing the notice can invalidate registered
consents. Agree a renewal plan first. For `ConsentRejected`, obtain a new answer under the current wording
instead of silently upgrading old evidence. Review unversioned answers collected while messaging was off.

A withdrawal stays local because all workshops share one Messages application. A central withdrawal could
block other workshops. Messages already accepted can still arrive. Respect a central STOP even if a local
answer changes. Agree a recovery procedure with Messages before resuming. Review retention for stored phone
numbers and restrict cross-workshop background scans.
