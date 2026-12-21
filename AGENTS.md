# Sankrav Garage — Agent Guide

Standalone mobile workshop job book (.NET backend + Angular PWA frontend). No project in this repository references Retail or Licensing assemblies.

## Project Documentation

| Working in | Read first | Architecture & invariants |
| --- | --- | --- |
| `src/backend/sankrav-garage/` | [Backend README](src/backend/sankrav-garage/README.md) | [Backend Architecture](src/backend/sankrav-garage/architecture_doc/architecture.md) |
| `src/frontend/sankrav-garage/` | [Frontend README](src/frontend/sankrav-garage/README.md) | [Frontend Architecture](src/frontend/sankrav-garage/architecture_doc/architecture.md) |
| `src/mobile/android/` | [Mobile README](src/mobile/README.md) | [Mobile Architecture](src/mobile/architecture_doc/architecture.md) |

## Toolchain & Quality Rules

- **Backend**: .NET SDK pinned in `global.json`, Central Package Management in `Directory.Packages.props`, solution `Sankrav.Garage.slnx`. Code style and size/complexity limits (`SG1001`–`SG1005`, `CA*`, `TreatWarningsAsErrors`) are enforced on every build via `.editorconfig`, `Directory.Build.props`, and `Directory.Build.targets`.
- **Frontend**: Bun workspace only (never `npm` or `yarn`). Run `bun run lint:frontend` from repo root to verify ESLint and Stylelint rules (`eslint.config.mjs`, `stylelint.config.mjs`).
- **Mobile (Android)**: Native Kotlin + Jetpack Compose with foldable support under `src/mobile/android/`, JDK 21, Gradle wrapper + dependency lockfiles (`lockAllConfigurations()`). Run `bun run check:mobile` and `bun run check:android` from repo root to enforce Kotlin PSI limits (file/function size, params, nesting, line length, theme/i18n/view-I/O/logging rules), `ktlint`, `detekt`, Android Lint, unit tests, license checks, and release APK verification.
- **Tests**: Backend uses parallel xUnit v3 (`Microsoft.Testing.Platform`) + Testcontainers PostgreSQL. Frontend uses Vitest + Playwright (`tests/frontend/e2e/`). Android uses JUnit unit tests, Compose/foldable `androidTest`, and Macrobenchmark.

## Cross-Cutting Security Invariants

1. **Row-Level Security**: Every workshop-scoped table enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` with transaction-local `set_config(..., true)` settings and a restricted runtime DB role (`NOBYPASSRLS`, no DDL).
2. **Safe Errors & Redacted Logs**: Every unhandled exception maps through `ExceptionHandlingMiddleware` + `SafeErrorFactory` (never leaking exception text or stack traces). All Serilog sinks sit behind `LogEventRedactor`, and OpenTelemetry spans pass through `SafeSpanProcessor`.
3. **Explicit Endpoint Access**: Every controller action declares `[PublicEndpoint]`, `[RequireSignedIn]`, or `[RequireGaragePermission(...)]`, verified by reflection tests.
4. **Shared-Phone & PWA Safety**: Service workers never cache `/api` responses (`ngsw-config.json`, `protected-api-worker.js`, `ngsw-bypass: true`). Signing out synchronously clears memory and storage before the network call.
5. **Sankrav Account**: One confidential Garage registration serves every front-end. Verify the local SDK feed with `bash eng/verify-identity.sh` before restore. Keep the five credential files and provider codes in the API. Only the private receiver accepts signed events and logout notices. Preserve the 300-second status limit, immutable session MFA evidence and the Owner requirement. Use [the local HTTPS stack](docs/garage-account-local.md) with a fresh database.
