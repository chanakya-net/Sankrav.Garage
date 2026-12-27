# Customer messages

See [connection setup](../README.md#customer-messages), [consent](job-received-message.md#customer-consent)
and [security decisions](../architecture_doc/architecture.md#customer-messages).

## Owner's decisions

- The approved templates are used unchanged (2026-12-27). A new revision needs Meta's approval, so do not submit, withdraw or publish one without asking the owner.
- Messages are always in English, never translated (2026-12-26).
- `garage_document_ready` is used as approved for now, although its text says the access details went by email (2026-12-26). A corrected text needs a new approval by Meta.
- Customer consent (changed on 2026-12-25): a switch on the customer form, on by default, with no time limit. See [Customer consent](job-received-message.md#customer-consent).

## Operator checks

1. Confirm Meta approval and publication to `sankrav-garage` independently in each environment. The
   [drafts](#template-drafts) were submitted through MetaTest. Revision 1 of `garage_job_received` was
   reported approved on 24 December 2026. Preserve its numbered order of workshop, vehicle, job number
   and phone, each limited to 64 characters. Check the actual wording with Meta because the catalog omits it.
2. Confirm `MessageTemplates`, `JobMessages`, `CustomerConsent` and `CustomerMessageKinds` migrations and runtime grants.
   Keep additions on rollback. Going back past `CustomerMessageKinds` while a delay or cancellation still waits
   sends it without checking that it is still true. Verify the API alone holds the AMQPS address, encryption key, status token
   and contact/file token. Confirm the notice version before enabling real sends. Azure Dev sends real messages.
3. Restart Garage after publishing or withdrawing templates. Run `messaging-check` and confirm the current
   revision. A cached template can outlast an outage. Agree any automatic refresh policy with the owner.
4. Test job received first on the allowlisted MetaTest phone. A real test was accepted by WhatsApp, but
   MetaTest gave no delivery receipt. Confirm arrival on the phone. Never resend solely for absent status.

## Intake receipt compatibility

The owner chose one six-digit format across WhatsApp and email. Meta rejected `XXXX-XXXX` and four digits
with error 100, accepted six digits, refused “opening your service intake document” and accepted “Vehicle intake”.
Limit intake codes to five wrong attempts, including older eight-character intake links. Keep other document
types on email because the approved code wording names the intake.

A rollback to eight-character validation prevents opening six-digit links. Staff should share again by email,
especially when the original link has no email address. Confirm the production destination with the owner.
Changing an approved button's Dev address requires fresh approval for affected templates. Keep approval
tokens out of durable message storage. A delayed-job notice needs an expected date.

## Template drafts

All six: Utility, Text, English (US), no header or footer. This is the wording as drafted with named variables; `garage_job_received` was registered with numbered ones in the same order.
The registered wording can differ from the draft. The wording and limits in Messages are what counts: every field was registered with a limit of 64.

#### `garage_job_received`

> Hello, {{workshop}} has received your vehicle {{vehicle}} and opened job number {{job_number}}. Please keep this number, as you will need it to view estimates and collect your vehicle. Call {{phone}} for any questions about this job.

#### `garage_estimate_ready`

> Hello, {{workshop}} has prepared the estimate for your vehicle {{vehicle}}. Please review it and tell us whether to go ahead with the work. You will need the job number from your first message to open it. Call {{phone}} for any questions about the estimate.

Button: **Review estimate**, address `https://garage.sankrav.com/a/`, limit 64, then the link's token.

#### `garage_job_delayed`

> Hello, the work on your vehicle {{vehicle}} at {{workshop}} is taking longer than planned. The new expected date is {{ready_date}}. We are sorry for the delay. Call {{phone}} for any questions about this job.

#### `garage_vehicle_ready`

> Hello, the work on your vehicle {{vehicle}} is complete and it is ready to collect from {{workshop}}. Please bring your job number {{job_number}} when you come. Call {{phone}} for any questions before you visit.

Registered differently: without the job number, and with two spelling mistakes in the fixed text. The owner accepted it as it is (2026-12-27).

#### `garage_document_ready`

> Hello, {{workshop}} has shared the {{document}} for your vehicle {{vehicle}}. Use the button below to open it. We have sent the access details to your email address. Call {{phone}} for any questions about this document.

Registered differently: the button is **Open**, address `https://garage.sankrav.com/`, limit 128, and Garage sends `d/<token>`.

#### `garage_job_cancelled`

> Hello, job number {{job_number}} for your vehicle {{vehicle}} at {{workshop}} has been cancelled. Please contact the workshop to arrange collection if your vehicle is still there. Call {{phone}} for any questions about this job.

| Variable | Type | Limit | Example |
|---|---|---|---|
| `workshop` | Text | 200 | Apex Motors |
| `vehicle` | Text | 40 | MH12AB1234 |
| `job_number` | Text | 40 | JC-1042 |
| `ready_date` | Date | 20 | 28 Dec 2026 |
| `phone` | Text | 32 | +91 98765 43210 |
| `document` | Text | 40 | service summary |

Do not put the job number or the price in `garage_estimate_ready`. The approval page asks for the job number to check who is opening it, so a forwarded message must not contain it. Keep offers and review requests out of all six, or Meta may class them as Marketing.
