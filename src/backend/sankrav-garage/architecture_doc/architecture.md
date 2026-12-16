# Sankrav Garage Backend — Architecture

Scope: `src/backend/sankrav-garage/`. Commands and local setup: [README](README.md). Frontend peer: [Frontend Architecture](../../frontend/sankrav-garage/architecture_doc/architecture.md).

## Dependency Boundaries

- `Sankrav.Garage.Domain` references only `ErrorOr` (no ASP.NET, EF Core, or outer-layer references).
- `Sankrav.Garage.Application` references only `Domain` and holds commands, queries, validators, and the single permission map (`GarageAction` / `RolePermissions`).
- No Garage assembly references any Retail, Merchant, or Licensing assembly (`BoundaryAndEndpointPolicyTests`).

## Required Host Wiring

1. `ExceptionHandlingMiddleware` + `SafeErrorFactory` + `SafeDiagnosticWriter` convert all failures to `application/problem+json` without leaking exception text or stack traces (`499` on caller disconnect; aborts if response started).
2. `WriteToRedactedSinks` wraps every Serilog sink (host and DI `ILogEventSink`) behind `LogEventRedactor`.
3. `SafeSpanProcessor` strips SQL text, query parameters, and exception messages/stack traces from OpenTelemetry spans before export.
4. `DatabaseLockTimeouts`, `BcryptPasswordHashing`, and `OpaqueTokenPrimitives` are registered as singletons. `Proxy:ForwardLimit` defaults to `1` (loopback only) for local/single-proxy runs; in Container Apps Dev/Prod deployments behind ingress + Node proxy (two hops), configure `Proxy__ForwardLimit=2` alongside `Proxy__KnownNetworks` or `Proxy__TrustPrivateNetworks=true` so real client IPs reach rate limiting.
5. `JwtBearerEvents.OnTokenValidated` verifies every authenticated request live against PostgreSQL (`LiveSessionAuthority`) in a single query.
6. Verification and password-reset emails are dispatched asynchronously on Wolverine's local `auth-emails` queue so public auth endpoints never wait on SMTP and cannot leak account existence via mail-server latency.

## Persistence, RLS, and Lock Ordering

- **Connection pool budget**: `EnforcePoolBudget` caps PostgreSQL pools at `12` connections per API replica.
- **Singleton row-lock interceptor**: Always register `RowLockCommandInterceptor.Instance` (never `new` per `DbContext`) so EF Core caches its internal service provider and enforces active-transaction + leading-tag validation.
- **Row-Level Security**: `workshops`, `workshop_members`, `staff_invitations`, and `staff_sessions` enforce `ENABLE` + `FORCE ROW LEVEL SECURITY`. Every transaction applies `set_config(..., true)` locally (`PostgresSessionSettings`), never leaving tenant settings on pooled connections.
- **Table & SQL manifests**: `TenantPolicyManifest` must classify every EF-mapped table (`TenantPolicyAndSchemaTests`). Business logic stays in C#; `SqlLogicPolicy_HasZeroUserDefinedTriggersOrFunctions` blocks unapproved triggers/functions.
- **Canonical lock orders** (deadlock-free):
  - Auth mutations: `staff_users` → `auth_verification_codes` / `staff_sessions`.
  - Member role change / removal (last-owner guard): `workshops` (`FOR UPDATE`) → `workshop_members` (`FOR UPDATE`) → set-based `staff_sessions` revocation.
  - Invitation acceptance: `staff_invitations` (`FOR UPDATE`) → `staff_users` → `workshop_members` → `staff_sessions`.
- **Refresh reuse revocation**: Presenting a consumed refresh token revokes the entire `FamilyId` using `CancellationToken.None` so client disconnects cannot abort revocation.
