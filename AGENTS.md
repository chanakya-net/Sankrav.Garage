# Sankrav Garage — Agent Guide

Standalone mobile workshop job book (.NET backend + Angular PWA frontend). No project in this repository references Retail or Licensing assemblies.

## Project Documentation

| Working in | Read first | Architecture & invariants |
| --- | --- | --- |
| `src/backend/sankrav-garage/` | [Backend README](src/backend/sankrav-garage/README.md) | [Backend Architecture](src/backend/sankrav-garage/architecture_doc/architecture.md) |
| `src/frontend/sankrav-garage/` | [Frontend README](src/frontend/sankrav-garage/README.md) | [Frontend Architecture](src/frontend/sankrav-garage/architecture_doc/architecture.md) |

## Toolchain & Quality Rules

- **Backend**: .NET SDK pinned in `global.json`, Central Package Management in `Directory.Packages.props`, solution `Sankrav.Garage.slnx`. Code style and size/complexity limits (`SG1001`–`SG1005`, `CA*`, `TreatWarningsAsErrors`) are enforced on every build via `.editorconfig`, `Directory.Build.props`, and `Directory.Build.targets`.
- **Frontend**: Bun workspace only (never `npm` or `yarn`). Run `bun run lint:frontend` from repo root to verify ESLint and Stylelint rules (`eslint.config.mjs`, `stylelint.config.mjs`).
- **Tests**: Backend uses parallel xUnit v3 (`Microsoft.Testing.Platform`) + Testcontainers PostgreSQL. Frontend uses Vitest + Playwright (`tests/frontend/e2e/`).

## Cross-Cutting Security Invariants

1. **Row-Level Security**: Every workshop-scoped table enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` with transaction-local `set_config(..., true)` settings and a restricted runtime DB role (`NOBYPASSRLS`, no DDL).
2. **Safe Errors & Redacted Logs**: Every unhandled exception maps through `ExceptionHandlingMiddleware` + `SafeErrorFactory` (never leaking exception text or stack traces). All Serilog sinks sit behind `LogEventRedactor`, and OpenTelemetry spans pass through `SafeSpanProcessor`.
3. **Explicit Endpoint Access**: Every controller action declares `[PublicEndpoint]`, `[RequireSignedIn]`, or `[RequireGaragePermission(...)]`, verified by reflection tests.
4. **Shared-Phone & PWA Safety**: Service workers never cache `/api` responses (`ngsw-config.json`, `protected-api-worker.js`, `ngsw-bypass: true`). Signing out synchronously clears memory and storage before the network call.
