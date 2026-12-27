# Sankrav Garage Backend

For boundaries, lock ordering, and security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

## Sign in with Sankrav Account

Follow the [local HTTPS instructions](identity/garage-account-local.md) to start the matching Identity and Garage stacks. Build a fresh database. The cutover migration stops on existing staff data, and rollback to the credential schema requires a new database. Never delete an existing database as part of starting this build.

See [operations and recovery](identity/garage-account-operations.md) for registration, certificates and network isolation.
Keep `RequireVerifiedEmail=false`. Garage verifies email on ordinary sign-in. An invitation proves ownership without returning the email.

## Build, Run, Test

Run from the repository root with Docker running. For the full stack, complete the HTTPS handoff first.
See [package setup](../../../eng/identity-packages.md) for private caches and verification.

```bash
# Fetch and verify both pinned package feeds before restore or Docker builds (Python 3.9+)
python3 eng/bootstrap-packages.py

# Build all backend projects and analyzers
(cd src/backend && dotnet build Sankrav.Garage.slnx)

# Run all unit and parallel Testcontainers PostgreSQL integration tests
(cd src/backend && dotnet test --solution Sankrav.Garage.slnx)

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

- For local runs, set `ConnectionStrings:GarageDatabase` and a private `Jwt:SigningKey` of at least 32 characters.
  For Entra authentication, configure `Database:UseEntraAuth`, host, port, database, username, pool size and `AZURE_CLIENT_ID`.
- Log levels are set under `Serilog:MinimumLevel`. Serilog ignores `Logging:LogLevel`. To see SQL locally, pass `Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore=Information` through Compose or `env` (a shell `export` rejects the dot).
- `/health` remains the public proxy check. The cluster uses `/health/live` and `/health/ready` internally. See [Garage on Azure Dev](../../../infra/azure/README.md).
- For Azure photos, set the HTTPS `PhotoStorage:BlobServiceUri` and the user-assigned `ManagedIdentityClientId` where applicable.
  Grant Storage Blob Data Contributor and Storage Blob Delegator. Keep shared keys off.
- For local photos with `dotnet run`, set `PhotoStorage__Provider=AzureBlob`, `PhotoStorage__CreateContainerIfNotExists=true`
  and use the Compose emulator string for `PhotoStorage__ConnectionString` with `BlobEndpoint=http://127.0.0.1:10010/devstoreaccount1;`.
  Port 10000 belongs to IntelliBill's emulator. Keep emulator exceptions local.
- Leave photo retention off until the owner approves the legal and business retention period.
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
- For Android push, supply `GARAGE_FIREBASE_PROJECT_ID` and `GARAGE_FIREBASE_SERVICE_ACCOUNT_JSON` together through
  a private local environment or secret store. Omit both to disable. See [push risks](architecture_doc/architecture.md#push-notifications-stage-3--s3-05).
- Configure `Email:Host` for local customer mail. Check the separate Identity mailbox for staff mail.
- Use `dotnet run -- codegen write` in the API project to regenerate Wolverine handlers. Keep the entry assembly
  as the application assembly because it contains the generated code used in production.

## Customer messages

Use the [operator checklist](messaging/garage-messaging-handoff.md) and [consent checks](messaging/job-received-message.md#customer-consent)
and the [package instructions](../../../eng/identity-packages.md) before setting `Messaging:Enabled=true`. Match the application ID, environment prefix, API base URL and notice version to Messages.
Use `Messaging:TemplateNames` for environment-specific IDs. Check the actual published names before overriding them.

Create the local application in Messages under **Applications → New application**. Save the following in
`~/.local/share/garage-private/messaging/messaging.env`, readable only by you. Percent-encode the broker password.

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

When introducing guided MFA, deploy the compatible Account host first. Apply `GuidedOwnerMfa` on an existing SSO
database before upgrading Garage. Keep the column on rollback. Only the original credential cutover needs a fresh database.

The [local HTTPS guide](identity/garage-account-local.md) explains how to run Garage with Sankrav Account. For a targeted PostgreSQL integration run use `dotnet test --project src/backend/tests/sankrav-garage/integration/Sankrav.Garage.Integration.Tests --filter-class '*GuidedOwnerTests'`.

## Migrations

The API never runs migrations at startup. Apply migrations using the migrator identity (`garage_migrator`), then grant DML-only rights to the restricted runtime role (`garage_app`, `NOBYPASSRLS`) via `scripts/db/local-garage-role.sql`.

Reapply the grants after every migration. Verify the runtime role cannot update or delete frozen document versions,
document photos, estimate lines, approvals, approval lines, work entries, customer history or workshop creation keys.
Check this on managed PostgreSQL too. Keep additive tables and columns during application rollback.

```bash
dotnet ef migrations add <Name> \
  --project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --startup-project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --output-dir Persistence/Migrations
```
