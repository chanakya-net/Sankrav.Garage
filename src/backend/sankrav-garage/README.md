# Sankrav Garage Backend

Clean Architecture .NET API (`Domain` → `Application` → `Infrastructure` → `Api`) backed by PostgreSQL with Row-Level Security, Wolverine + FluentValidation + ErrorOr, BCrypt/JWT sessions, and DB-backed rate limiting.

For boundaries, lock ordering, and security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

## Build, Run, Test

```bash
# Build all backend projects and analyzers
dotnet build Sankrav.Garage.slnx

# Run all unit and parallel Testcontainers PostgreSQL integration tests
dotnet test --solution Sankrav.Garage.slnx

# Full local stack: PostgreSQL, role bootstrap, migration bundle, runtime grants, API, web, Mailpit
docker compose --profile full up -d --build

# PostgreSQL only (for dotnet run / ng serve)
docker compose up -d
```

| Service | URL (loopback only) | Port variable |
| --- | --- | --- |
| Web (PWA, forwards `/api` to the API) | http://localhost:4100 | `GARAGE_WEB_PORT` |
| API | http://localhost:8080/health | `GARAGE_API_PORT` |
| Mailpit (verification codes, invitations) | http://localhost:8026 | `GARAGE_MAILPIT_UI_PORT` |
| PostgreSQL | localhost:5432 | `GARAGE_POSTGRES_PORT` |

Override ports in a git-ignored root `.env` (see `.env.example`) when another stack already holds them.

## Local Configuration Traps

- `ConnectionStrings:GarageDatabase` and `Jwt:SigningKey` (minimum 32 characters) are required at startup.
- Outside `Development` (or when `Database:RequireRestrictedRuntimeRole=true`), `RuntimeRoleGuard` aborts startup if the database connection uses a `SUPERUSER` or `BYPASSRLS` role.
- When `Email:Host` is empty in local development, `MailKitAuthEmailSender` skips SMTP delivery without failing registration or invitations.
- `Program.cs` hands over to JasperFx only when the first argument is a command (`dotnet run -- codegen write`). The Docker build runs that command so Production loads Wolverine handlers statically; the generated code goes into the Api assembly, which is why Wolverine's `ApplicationAssembly` stays the entry assembly and handlers are found through `Discovery.IncludeAssembly`.

## Migrations

The API never runs migrations at startup. Apply migrations using the migrator identity (`garage_migrator`), then grant DML-only rights to `garage_app` via `scripts/db/local-garage-role.sql`.

```bash
dotnet ef migrations add <Name> \
  --project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --startup-project src/backend/sankrav-garage/Sankrav.Garage.Infrastructure/Sankrav.Garage.Infrastructure.csproj \
  --output-dir Persistence/Migrations
```
