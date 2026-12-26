# Sankrav Garage Backend

Clean Architecture .NET API (`Domain` → `Application` → `Infrastructure` → `Api`) backed by PostgreSQL with Row-Level Security, Wolverine + FluentValidation + ErrorOr, Sankrav Account sign-in and Garage JWT sessions, and DB-backed rate limiting.

For boundaries, lock ordering, and security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

## Sign in with Sankrav Account

Follow the [local HTTPS instructions](identity/garage-account-local.md) to start the matching Identity and Garage stacks. Build a fresh database. The cutover migration stops on existing staff data, and rollback to the credential schema requires a new database. Never delete an existing database as part of starting this build.

One confidential registration, `garage-web-<environment>`, serves every channel. The API alone reads the five mounted credentials for code redemption, invitations, status, signals and signed deliveries. Public HTTPS traffic goes through the web proxy to port 8080. Port 8081 receives only Identity's two delivery paths. Locally, a separate HTTPS proxy forwards them. In Azure Dev, the web app forwards them from a separate public host name. Set `ASPNETCORE_HTTP_PORTS=8080;8081` inside the isolated API network. Never publish either container port directly. Allow only the actual proxy IPs in `Proxy:KnownProxies`.

The `GarageIdentity` settings in `appsettings.json` describe local development. Supply the environment's exact issuer, registration, HTTPS public origin, distinct receiver origin, credential references, secret directory, channel return links and a persistent `KeyDirectory` shared only by replicas in that environment. Keep the key files on an access-controlled encrypted volume. Production refuses test domains and nonstandard HTTPS ports. Set `AdmissionPaused=true` and restart all replicas to pause new sessions while still processing revocations. See the [operations notes](identity/garage-account-operations.md).

A hosted environment can collect the registration and its five credentials from Sankrav Identity's Publisher instead of mounted files. Set `Publisher` (HTTPS address), `Workload` (the name Publisher knows this deployment by), `ClientCertificate` and `ClientPrivateKey` (absolute paths to PEM files), and keep `Issuer`, `PublicOrigin`, `ReceiverOrigin` and `ClientId`. The API then starts without a registration, answers `503` to sign-in, and opens it when Publisher activates one. An empty `Publisher` keeps the mounted files, as in local development.

`RequireVerifiedEmail` must stay `false`. Garage checks for a verified email itself at ordinary sign-in, and invitation results carry no email.

## Build, Run, Test

```bash
# Verify the pinned local package feeds before restore
bash eng/verify-identity.sh
bash eng/verify-messaging.sh

# Build all backend projects and analyzers
(cd src/backend && dotnet build Sankrav.Garage.slnx)

# Run all unit and parallel Testcontainers PostgreSQL integration tests
(cd src/backend && dotnet test --solution Sankrav.Garage.slnx)

# Full local stack: PostgreSQL, Azurite, role bootstrap, migration bundle, runtime grants, API, web, Mailpit
docker compose --env-file .env -f src/backend/docker-compose.yml -f src/backend/docker-compose.identity.yml --profile full up -d --build

# PostgreSQL and Azurite only (for dotnet run / ng serve)
docker compose --env-file .env -f src/backend/docker-compose.yml up -d
```

| Service | URL (loopback only) | Port variable |
| --- | --- | --- |
| Web and API via the HTTPS overlay | https://garage.sankrav.test | 443 |
| Health through the proxy | https://garage.sankrav.test/health | 443 |
| Mailpit (customer mail) | http://localhost:8026 | `GARAGE_MAILPIT_UI_PORT` |
| PostgreSQL | localhost:5432 | `GARAGE_POSTGRES_PORT` |
| Azurite (photo storage emulator) | http://localhost:10010/devstoreaccount1 | `GARAGE_AZURITE_BLOB_PORT` |

Override ports in a git-ignored root `.env` (see `src/backend/.env.example`) when another stack already holds them.

## Local Configuration Traps

- Local builds require `ConnectionStrings:GarageDatabase`. Azure uses `Database:UseEntraAuth=true` with `Host`, `Port`, `Database`, `Username` and `MaxPoolSize` in the Database section and `AZURE_CLIENT_ID`. The API and EF bundle share certificate verification and token renewal. All API builds require `Jwt:SigningKey` (minimum 32 characters).
- Log levels are set under `Serilog:MinimumLevel`. Serilog ignores `Logging:LogLevel`. To see SQL locally, pass `Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore=Information` through Compose or `env` (a shell `export` rejects the dot).
- `/health` remains the public proxy check. The cluster uses `/health/live` and `/health/ready` internally. See [Garage on Azure Dev](../../../infra/azure/README.md).
- Outside `Development` (or when `Database:RequireRestrictedRuntimeRole=true`), `RuntimeRoleGuard` aborts startup if the database connection uses a `SUPERUSER` or `BYPASSRLS` role.
- Photos (`PhotoStorage` section): `Provider` is `AzureBlob` or `Disabled`. `Disabled` is accepted only in Development and Testing, and photo endpoints then answer `503`. In Azure set `BlobServiceUri` (https) and, for a user-assigned identity, `ManagedIdentityClientId`; the identity needs *Storage Blob Data Contributor* and *Storage Blob Delegator*. `ConnectionString`, `CreateContainerIfNotExists` and `EmulatorPublicBlobEndpoint` are accepted only for the Azurite account `devstoreaccount1`, because real accounts have shared keys switched off. Outside Development and Testing, Azurite also needs `AllowEmulator=true`; only `docker-compose.yml` sets it, because its API runs as Production. To use Azurite with `dotnet run`, set `PhotoStorage__Provider=AzureBlob`, `PhotoStorage__CreateContainerIfNotExists=true` and `PhotoStorage__ConnectionString` to the emulator string from `docker-compose.yml` with `BlobEndpoint=http://127.0.0.1:10010/devstoreaccount1;` (`UseDevelopmentStorage=true` assumes port 10000, which IntelliBill's Azurite uses).
- Photo retention (`PhotoRetention` section): `Enabled` (default `false`) and `KeepDaysAfterClose` (default `365`). Leave it off until the keep period is agreed; when on, photos of jobs closed longer than that are deleted once a day, with their location.
- Storage per workshop. `FORCE ROW LEVEL SECURITY` applies even to the table owner, so run this as a superuser or a role with `BYPASSRLS`; the runtime role sees only the workshop set in `app.workshop_id`:

  ```sql
  SELECT w.name,
         SUM(d.photos_added - d.photos_deleted)                 AS photos,
         pg_size_pretty(SUM(d.bytes_added - d.bytes_deleted))  AS stored,
         MIN(d.day)                                             AS since
  FROM workshop_storage_days d
  JOIN workshops w ON w.id = d.workshop_id
  GROUP BY w.name
  ORDER BY SUM(d.bytes_added - d.bytes_deleted) DESC;
  ```
- Push notifications (`Push` section, Android only): set **both** `Push:Firebase:ProjectId` and `Push:Firebase:ServiceAccountJson` (or `ServiceAccountFile`) to send FCM pushes; leave both empty and pushes are off (phones can still register, nothing is sent, the dispatcher does not run). Setting only one fails startup. `Push:PollIntervalSeconds` (default `5`) is the dispatcher interval. In Docker set `GARAGE_FIREBASE_PROJECT_ID` and `GARAGE_FIREBASE_SERVICE_ACCOUNT_JSON` in `.env`. The service-account JSON is a secret: keep it in a secret store. Contract, error codes and guarantees: [architecture](architecture_doc/architecture.md#push-notifications-stage-3--s3-05).
- When `Email:Host` is empty in local development, `MailKitAuthEmailSender` skips customer mail. Staff mail comes from Sankrav Account.
- `Program.cs` hands over to JasperFx only when the first argument is a command (`dotnet run -- codegen write`). The Docker build runs that command so Production loads Wolverine handlers statically; the generated code goes into the Api assembly, which is why Wolverine's `ApplicationAssembly` stays the entry assembly and handlers are found through `Discovery.IncludeAssembly`.

## Customer messages

Garage can send WhatsApp messages to customers through Sankrav Messages. Two flows use it: the intake receipt and the job received message. The [handoff](messaging/garage-messaging-handoff.md) lists what is left. It is off unless `Messaging:Enabled` is `true`; the API then refuses to start with an incomplete connection.

- Code: `ICustomerMessaging` (Application) sends a message and reads its status. `IMessageTemplateCatalog` lists the templates published to Garage from Garage's own database. The caller must check the workshop, customer, consent and template first. See the [architecture](architecture_doc/architecture.md#customer-messages).
- Templates: when messaging is on, the API downloads the published templates once at start and saves them in `message_templates`. If Messages is down, the API still starts, keeps the last saved copy and tries again every minute until it succeeds. Restart the API to pick up a template published or withdrawn later. Migration `MessageTemplates` adds this one empty table (keep it when rolling the application back); re-run the grants stage of `scripts/db/local-garage-role.sql` (or its equivalent) after it. No extra revoke is needed.
- Intake receipt: when an intake is finished on the web, the receipt and its share link are made without a press. The access code goes to the customer by WhatsApp (`garage_intake_form`), and so does the link (`garage_document_ready`). This needs messaging on, both templates published, an Indian mobile number and the customer's Yes. Otherwise, or when WhatsApp does not take the code, the code goes by email if there is an address. Messages are always in English. No migration is needed.
- Job received: staff press **Send** on the job's Intake tab (web or Android) to tell the customer the vehicle was received. This one is never sent automatically. The button needs messaging on, the published template `garage_job_received` and an Indian mobile number for the customer (`+91` is added to ten digits when the customer is saved). Migration `JobMessages` adds one empty table, `job_messages` (keep it when rolling the application back); re-run the grants stage after it.
- Consent: the customer form has a switch for WhatsApp messages, on by default. Only a customer whose saved answer is Yes can get a message, and Garage registers that answer with Messages first. Migration `CustomerConsent` adds columns to `customers` and `job_messages`, and no existing customer gets an answer; keep them when rolling the application back. See [Customer consent](messaging/job-received-message.md#customer-consent).
- Packages: `MessageBridge.Contracts` and `MessageBridge.Publisher` come from `eng/messaging`. Run `bash eng/verify-messaging.sh` before restore. `2.0.0-preview.1.local.1` was packed on 2026-12-23 from the code now in [Messages PR 93](https://github.com/chanakya-net/Sankrav.Messages/pull/93), before it was committed, so the commit named inside the packages does not contain that code. Replace them once that PR is merged: pack both with a new version, then update `Directory.Packages.props`, `eng/verify-messaging.sh` and `SHA256SUMS`.
- Settings: `Messaging:EnvironmentPrefix`, `ApplicationId`, `ApiBaseUrl`, `StatusToken`, `ContactToken` (registers consents), `ConsentNotice` (the version of the consent wording, the same as in Messages) and, for a private certificate authority, `CaCertificateFile`. `ContactToken` may be empty only in Development and Testing; no consent is registered then. The publisher reads `GARAGE_MESSAGING_AMQP_URI` and `GARAGE_MESSAGING_ENCRYPTION_KEY` straight from the environment. Outside Development and Testing the broker address must be `amqps://`.
- Template names: `Messaging:TemplateNames:<Garage's name>` gives the ID of a template that has another one in this Messages environment, such as `Messaging__TemplateNames__garage_intake_form=garage_inrake_car`. Garage's own names are `garage_intake_form`, `garage_document_ready` and `garage_job_received`. `messaging-check` shows whether all three can be used, and what is published when one cannot. The access code template may have a fixed purpose or leave it to Garage, which then sends "Vehicle intake". Meta refuses a long purpose.
- Test number: `Messaging:TestRecipient` sends every WhatsApp message to one Indian mobile number instead of the customer's. It is for local testing only: the API refuses to start with it outside Development and Testing.

To connect a local stack, create the application in Messages (**Applications → New application**) and save its credentials in `~/.local/share/garage-private/messaging/messaging.env`, readable only by you. Percent-encode the broker password:

```sh
GARAGE_MESSAGING_AMQP_URI=amqp://<broker username>:<encoded broker password>@messages-broker:5672/%2F
GARAGE_MESSAGING_ENCRYPTION_KEY=<encryption key>
Messaging__StatusToken=<template and status token>
Messaging__TestRecipient=<the number MetaTest may send to>
```

Leave out the contact and file token locally: MetaTest checks no consent and refuses registrations. Add `-f src/backend/docker-compose.messaging.yml` after the identity overlay in the Compose command. `GARAGE_MESSAGING_DIR`, `MESSAGES_CA_FILE` and `MESSAGES_NETWORK` override the locations. Then check the connection, which publishes nothing:

```sh
docker exec <prefix>_api dotnet Sankrav.Garage.Api.dll messaging-check
```

The check cannot prove that the encryption key is right. Only a real message does.

The button in the link message always opens `https://garage.sankrav.com`, because that address is part of the approved template. To follow such a link to the local stack, run `bun scripts/identity/local-garage-window.mjs`. It opens a temporary browser window in which that address leads to the local Garage. Your normal browser and computer settings stay as they are, and closing the window removes it.

## Guided Owner sign-in

Use the matching Account host with the scoped MFA request and the SDK pinned in `src/backend/Directory.Packages.props`. Deploy Identity first. On an existing SSO database, apply the additive `GuidedOwnerMfa` migration before updating the Garage API. This adds a default-false flag for mobile sign-in attempts and preserves staff, workshops and jobs. The original credential cutover's fresh database requirement applies only to pre-SSO installations. Keep the column during an application rollback.

The [local HTTPS guide](identity/garage-account-local.md) explains how to run Garage with Sankrav Account. For a targeted PostgreSQL integration run use `dotnet test --project src/backend/tests/sankrav-garage/integration/Sankrav.Garage.Integration.Tests --filter-class '*GuidedOwnerTests'`.

## Migrations

The API never runs migrations at startup. Apply migrations using the migrator identity (`garage_migrator`), then grant DML-only rights to the restricted runtime role (`garage_app`, `NOBYPASSRLS`) via `scripts/db/local-garage-role.sql`.

**Deployment invariant for shared documents**: In every environment (including managed PostgreSQL / Azure), ensure the runtime role has `REVOKE UPDATE, DELETE ON TABLE document_versions, document_photos` (as in `scripts/db/local-garage-role.sql`). Even if grants differ, PostgreSQL `FORCE ROW LEVEL SECURITY` in the migration defines only `SELECT` and `INSERT` policies on both tables so no non-`BYPASSRLS` role can update or delete frozen document versions.

**Deployment invariant for work records (Stage 5)**: likewise run `REVOKE UPDATE, DELETE ON TABLE estimate_lines, approvals, approval_lines, work_entries` for the runtime role. The migration gives these tables only `SELECT` and `INSERT` policies under `FORCE ROW LEVEL SECURITY`. Approval identity checks use the existing `Documents:AccessCodeHmacKey`, so no new secret is needed.

**Deployment invariant for workshop creation keys**: migration `WorkshopCreationKeys` adds one empty table (no existing rows change). Re-run the grants stage of `scripts/db/local-garage-role.sql` (or its equivalent) so the runtime role can `SELECT, INSERT` it, and `REVOKE UPDATE, DELETE ON TABLE workshop_creation_keys`; the table has only `SELECT` and `INSERT` policies under `FORCE ROW LEVEL SECURITY`.

**Push notifications (Stage 3)**: migration `PushNotifications` adds two empty tables (`device_push_tokens`, `push_deliveries`) and `staff_alerts.push_pending` (default `false`, so existing alerts are never pushed). Re-run the grants stage of `scripts/db/local-garage-role.sql` (or its equivalent): the runtime role needs `SELECT, INSERT, UPDATE, DELETE` on both new tables, which the existing `ON ALL TABLES` grant gives; no extra revoke is needed.

```bash
dotnet ef migrations add <Name> \
  --project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --startup-project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --output-dir Persistence/Migrations
```
