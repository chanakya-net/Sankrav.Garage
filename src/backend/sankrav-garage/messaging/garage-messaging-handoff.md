# Customer messages: handoff

Status on 2026-12-23. Garage is connected to Sankrav Messages (WhatsApp), but **no Garage action sends a message yet**. Messaging is off by default.

Setup and commands are in the [backend README](../README.md#customer-messages). The rules a sending flow must keep are in the [architecture guide](../architecture_doc/architecture.md#customer-messages).

## Done in this PR

| Part | What it does | Where |
|---|---|---|
| Sending | Hands one message to Messages over an encrypted queue | `ICustomerMessaging`, `SankravMessaging` |
| Status | Reads what happened to a message | `ICustomerMessaging.GetStatusAsync` |
| Templates | Downloads the published templates once at start and saves them in `message_templates`. If Messages is down, Garage still starts, keeps the last copy and retries every minute | `MessageTemplateWorker`, `IMessageTemplateCatalog` |
| Connection check | `messaging-check` tests settings, templates, status and broker sign-in without sending | `MessagingCheckCommand` |
| Safety | Refuses to start with an incomplete connection, needs `amqps://` outside Development and Testing, and removes broker credentials from logs | `MessagingOptions`, `LogEventRedactor` |
| Local setup | Optional Compose overlay. A relay keeps the API off the Messages network | `src/backend/docker-compose.messaging.yml` |
| Packages | `MessageBridge.Contracts` and `MessageBridge.Publisher`, with a checksum check in CI | `eng/messaging`, `eng/verify-messaging.sh` |

### What was proven

- One real test message, sent with Garage's own sending code to the allowlisted MetaTest number, was **accepted by WhatsApp**. This also proved the encryption key. Delivery has to be confirmed on the phone, because MetaTest reports none.
- Garage's startup code saved the published template from the running Messages stack into a temporary database. After a restart with Messages unreachable, the saved copy was still there.

### What was not tested

- The complete Garage app running with messaging on. The two checks above used small temporary programs around Garage's real code.
- Any Azure environment.

## Pending before Garage can message customers

### 1. Templates (Harbour and Meta)

- [ ] Get the six drafts [below](#template-drafts) approved. They pass Messages' own checker, but Meta decides. Check their current state in Harbour.
- [ ] Before creating the two with buttons, add `https://garage.sankrav.com/a/` and `https://garage.sankrav.com/d/` to the application's **Trusted HTTPS prefixes**.
- [ ] Publish each approved template to `sankrav-garage`, then restart Garage so it downloads them.

### 2. Decisions for the owner

- [ ] Which event sends first. Suggested: job received, then vehicle ready, then estimate ready.
- [ ] Automatic, or only when staff press a button? Can a workshop turn messages off?
- [ ] How the customer agrees to WhatsApp messages, and how they stop them.
- [ ] Refresh the templates while Garage runs? Today a template published or withdrawn later is noticed only after a restart. An hourly refresh is suggested.
- [ ] The production web address. `garage.sankrav.com` is Azure Dev. A button's address is part of the approved template, so a different one needs new versions of those two templates.

### 3. Code

- [ ] **Consent.** Garage records none today. Save who agreed, when and for what, and check it again just before sending.
- [ ] **Phone number.** Messages needs the full international form, such as `+91…`. Garage's normalized phone keeps digits only, so a number saved without a country code needs a safe rule. Never guess silently.
- [ ] **Outbox.** Save the message in the same transaction as the job change and send it after commit. It is workshop data, so it needs row-level security and an entry in `TenantPolicyManifest`.
- [ ] **Sending worker.** Retry `Unavailable` with the same message ID and content until it expires (24 hours at most). Treat `Rejected` as final. Stay within the limits set for the application, currently 2 a second, 100 a day and 2,000 a month.
- [ ] **Filling a template.** Map job data to fields by name, and check for a missing or too long value and for a template that is no longer published. Skip the delayed message when the job has no expected date.
- [ ] **Links.** Only a hash of an approval link's token is stored, so the outbox needs a safe way to build the button. Use a Text template with a website button. `CustomerMessage` does not support the SecureLink, Attachment or Image variants.
- [ ] **Status and history.** Save the status, applying only a higher version, and show it on the job.
- [ ] **Web and Android.** Consent, a send button if chosen, and the message status.

### 4. Packages

- [ ] Replace `2.0.0-preview.1.local.1` after [Messages PR 93](https://github.com/chanakya-net/Sankrav.Messages/pull/93) merges. The README lists the files to change.

### 5. Deployment

- [ ] On each existing database, run migration `MessageTemplates` and then the grants script. It adds one empty table. A rollback keeps the table.
- [ ] Azure has no messaging settings yet. It needs a reachable Messages environment, an `amqps://` address and the three secrets, held by the API only.
- [ ] Keep `Messaging:Enabled` false until those are in place.

## Suggested next step

Build "job received" from start to finish with consent and the outbox, test it on MetaTest, then add the other events on the same path.

## Facts to remember

- `Queued` means Messages has the message. `Accepted` means WhatsApp took it. Neither means the customer received it.
- A status can be missing just after sending. Do not send again because of that.
- MetaTest sends only to its one allowlisted number.
- The template list gives field names and limits, but not the message wording.

## Template drafts

All six: Utility, Text, English (US), named variables, no header or footer.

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

Button: **Open document**, address `https://garage.sankrav.com/d/`, limit 64, then the link's token.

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
