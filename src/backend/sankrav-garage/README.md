# Sankrav Garage Backend

Clean Architecture .NET API (`Domain` → `Application` → `Infrastructure` → `Api`) backed by PostgreSQL with Row-Level Security, Wolverine + FluentValidation + ErrorOr, BCrypt/JWT sessions, and DB-backed rate limiting.

For boundaries, lock ordering, and security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

## Build, Run, Test

```bash
# Build all backend projects and analyzers
dotnet build Sankrav.Garage.slnx

# Run all unit and parallel Testcontainers PostgreSQL integration tests
dotnet test --solution Sankrav.Garage.slnx

# Start local PostgreSQL + migrator + restricted runtime role + API
docker compose --profile full up --build
```

## Local Configuration Traps

- `ConnectionStrings:GarageDatabase` and `Jwt:SigningKey` (minimum 32 characters) are required at startup.
- Outside `Development` (or when `Database:RequireRestrictedRuntimeRole=true`), `RuntimeRoleGuard` aborts startup if the database connection uses a `SUPERUSER` or `BYPASSRLS` role.
- When `Email:Host` is empty in local development, `MailKitAuthEmailSender` skips SMTP delivery without failing registration or invitations.

## Migrations

The API never runs migrations at startup. Apply migrations using the migrator identity (`garage_migrator`), then grant DML-only rights to `garage_app` via `scripts/db/local-garage-role.sql`.

```bash
dotnet ef migrations add <Name> \
  --project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --startup-project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --output-dir Persistence/Migrations
```
