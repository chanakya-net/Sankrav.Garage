# Customer messages: handoff

Status on 2026-12-26. The intake receipt's access code and link go out by themselves when an intake is finished on the web. Staff can send the first message, **job received**, with a button on the job (web and Android). Messaging is off by default, and the message cannot be sent until its approved template is published to Garage.

A plain summary of what was built and what is left is in [Job received message](job-received-message.md). Setup and commands are in the [backend README](../README.md#customer-messages). The rules a sending flow must keep are in the [architecture guide](../architecture_doc/architecture.md#customer-messages).

## Owner's decisions

- The intake access code and the receipt link are sent automatically, without a button (2026-12-26). The job received message still has its button.
- Messages are always in English, never translated (2026-12-26).
- `garage_document_ready` is used as approved for now, although its text says the access details went by email (2026-12-26). A corrected text needs a new approval by Meta.
- For local testing, one setting sends every message to a fixed test number (2026-12-26).
- Only Indian numbers. Staff type ten digits and Garage adds `+91` when it saves. Any other number is refused.
- Customer consent (changed on 2026-12-25): a switch on the customer form, on by default, with no time limit. See [Customer consent](job-received-message.md#customer-consent).
- Job received comes first.

## Done

| Part | What it does | Where |
|---|---|---|
| Sending | Hands one message to Messages over an encrypted queue | `ICustomerMessaging`, `SankravMessaging` |
| Status | Reads what happened to a message | `ICustomerMessaging.GetStatusAsync` |
| Templates | Downloads the published templates once at start and saves them in `message_templates`. If Messages is down, Garage still starts, keeps the last copy and retries every minute | `MessageTemplateWorker`, `IMessageTemplateCatalog` |
| Connection check | `messaging-check` tests settings, templates, status and broker sign-in without sending | `MessagingCheckCommand` |
| Safety | Refuses to start with an incomplete connection, needs `amqps://` outside Development and Testing, and removes broker credentials from logs | `MessagingOptions`, `LogEventRedactor` |
| Local setup | Optional Compose overlay. A relay keeps the API off the Messages network | `src/backend/docker-compose.messaging.yml` |
| Packages | `MessageBridge.Contracts` and `MessageBridge.Publisher`, with a checksum check in CI | `eng/messaging`, `eng/verify-messaging.sh` |
| Intake receipt | Sends the access code and the link when the share link is made, follows the status and falls back to email | `DocumentMessageLookup`, `DocumentMessageComposer`, `DocumentWhatsAppHandler` |
| Job received | A button on the job's Intake tab for Owner, Manager and Adviser. The message is saved with the job, sent by a background worker, retried safely and shown with its status | `JobMessagesController`, `JobMessagePersistence`, `JobMessageDispatcher`, `job_messages` |

### What was proven

- One real test message, sent with Garage's own sending code to the allowlisted MetaTest number, was **accepted by WhatsApp**. This also proved the encryption key. Delivery has to be confirmed on the phone, because MetaTest reports none.
- Garage's startup code saved the published template from the running Messages stack into a temporary database. After a restart with Messages unreachable, the saved copy was still there.

### What was not tested

- The complete Garage app running with messaging on. The two checks above used small temporary programs around Garage's real code.
- Any Azure environment.

## Pending before customers get messages

### 1. Templates (Harbour and Meta)

- [x] The six drafts [below](#template-drafts) are submitted from local MetaTest, with `https://garage.sankrav.com/` as trusted prefix.
- [x] Meta approved `garage_job_received` revision 1 (reported by the Messages session on 2026-12-24). Its fields are numbered, not named: `1` workshop, `2` vehicle, `3` job number, `4` phone, 64 characters each.
- [ ] Meta approves the other five. Check whether their fields are numbered too.
- [ ] Publish each approved template to `sankrav-garage`, then restart Garage so it downloads them. Until then the button is replaced by "This message is not ready to be sent yet."
- [ ] Check which templates the Messages environment on Azure Dev has. Approval there is separate from local MetaTest.

### 2. Decisions for the owner

- [x] **Consent on Azure Dev.** Decided on 2026-12-25: Garage saves the customer's answer and registers it with Messages before each message.
- [ ] Refresh the templates while Garage runs? Today a template published or withdrawn later is noticed only after a restart. An hourly refresh is suggested.
- [ ] The production web address. `garage.sankrav.com` is Azure Dev. A button's address is part of the approved template, so a different one needs new versions of those two templates.

### 3. Code

- [ ] The other five messages, on the same path: add a `JobMessageKind`, its template in `JobMessageComposer`, and its wording on web and Android. Skip the delayed message when the job has no expected date.
- [ ] **Links.** Only a hash of an approval link's token is stored, so the outbox needs a safe way to build the button. Use a Text template with a website button. `CustomerMessage` does not support the SecureLink, Attachment or Image variants.
- [ ] Delete old `job_messages` rows. They hold customer numbers and are kept for now.

### 4. Packages

- [ ] Rebuild `2.0.0-preview.1.local.1` from Messages `main` before a release, so its source is traceable. [Messages PR 93](https://github.com/chanakya-net/Sankrav.Messages/pull/93) is merged, and a comparison on 2026-12-24 found no difference in behaviour. The README lists the files to change.

### 5. Deployment

- [ ] On each existing database, run migrations `MessageTemplates`, `JobMessages` and `CustomerConsent`, then the grants script. The first two each add one empty table; the third adds empty columns to `customers` and `job_messages`. A rollback keeps them.
- [ ] Garage on Azure has no messaging settings yet. It needs the `amqps://` address of Messages on Azure Dev and the four secrets (broker address, encryption key, status token, contact and file token), held by the API only, and `Messaging:ConsentNotice`. That environment sends real WhatsApp messages.
- [ ] Keep `Messaging:Enabled` false until those are in place.

## Suggested next step

When `garage_job_received` is published, send one from a job to the allowlisted MetaTest number. Then add vehicle ready.

## Facts to remember

- `Queued` means Messages has the message. `Accepted` means WhatsApp took it. Neither means the customer received it.
- A status can be missing just after sending. Do not send again because of that.
- MetaTest sends only to its one allowlisted number.
- The template list gives field names and limits, but not the message wording.

## Template drafts

All six: Utility, Text, English (US), no header or footer. This is the wording as drafted with named variables; `garage_job_received` was registered with numbered ones in the same order.

#### `garage_job_received`

> Hello, {{workshop}} has received your vehicle {{vehicle}} and opened job number {{job_number}}. Please keep this number, as you will need it to view estimates and collect your vehicle. Call {{phone}} for any questions about this job.

#### `garage_estimate_ready`

> Hello, {{workshop}} has prepared the estimate for your vehicle {{vehicle}}. Please review it and tell us whether to go ahead with the work. You will need the job number from your first message to open it. Call {{phone}} for any questions about the estimate.

Button: **Review estimate**, address `https://garage.sankrav.com/a/`, limit 64, then the link's token.

#### `garage_job_delayed`

> Hello, the work on your vehicle {{vehicle}} at {{workshop}} is taking longer than planned. The new expected date is {{ready_date}}. We are sorry for the delay. Call {{phone}} for any questions about this job.

#### `garage_vehicle_ready`

> Hello, the work on your vehicle {{vehicle}} is complete and it is ready to collect from {{workshop}}. Please bring your job number {{job_number}} when you come. Call {{phone}} for any questions before you visit.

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
