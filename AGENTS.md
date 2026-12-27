# Sankrav Garage — Agent Guide

Standalone mobile workshop job book (.NET backend + Angular PWA frontend). No project in this repository references Retail or Licensing assemblies.

## Project Documentation

| Working in | Read first | Architecture & invariants |
| --- | --- | --- |
| `src/backend/sankrav-garage/` | [Backend README](src/backend/sankrav-garage/README.md) | [Backend Architecture](src/backend/sankrav-garage/architecture_doc/architecture.md) |
| `src/frontend/sankrav-garage/` | [Frontend README](src/frontend/sankrav-garage/README.md) | [Frontend Architecture](src/frontend/sankrav-garage/architecture_doc/architecture.md) |
| `src/mobile/android/` | [Mobile README](src/mobile/README.md) | [Mobile Architecture](src/mobile/architecture_doc/architecture.md) |

## Toolchain & Quality Rules

- **Backend**: .NET SDK pinned in `src/backend/global.json`, Central Package Management in `src/backend/Directory.Packages.props`, solution `src/backend/Sankrav.Garage.slnx`. Code style and size/complexity limits (`SG1001`–`SG1005`, `CA*`, `TreatWarningsAsErrors`) are enforced on every build via `src/.editorconfig`, `src/backend/Directory.Build.props`, and `src/backend/Directory.Build.targets`.
- **Frontend**: Bun workspace only (never `npm` or `yarn`). Run `bun run --cwd src lint:frontend` from repo root to verify ESLint and Stylelint rules (`src/frontend/eslint.config.mjs`, `src/frontend/stylelint.config.mjs`).
- **Mobile (Android)**: Native Kotlin + Jetpack Compose with foldable support under `src/mobile/android/`, JDK 21, Gradle wrapper + dependency lockfiles (`lockAllConfigurations()`). Run `bun run --cwd src check:mobile` and `bun run --cwd src check:android` from repo root to enforce Kotlin PSI limits (file/function size, params, nesting, line length, theme/i18n/view-I/O/logging rules), `ktlint`, `detekt`, Android Lint, unit tests, license checks, and release APK verification.
- **Tests**: Backend uses parallel xUnit v3 (`Microsoft.Testing.Platform`) + Testcontainers PostgreSQL. Frontend uses Vitest + Playwright (`src/frontend/tests/e2e/`). Android uses JUnit unit tests, Compose/foldable `androidTest`, and Macrobenchmark.

## Cross-Cutting Security Invariants

1. **Row-Level Security**: Every workshop-scoped table enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` with transaction-local `set_config(..., true)` settings and a restricted runtime DB role (`NOBYPASSRLS`, no DDL).
2. **Safe Errors & Redacted Logs**: Every unhandled exception maps through `ExceptionHandlingMiddleware` + `SafeErrorFactory` (never leaking exception text or stack traces). All Serilog sinks sit behind `LogEventRedactor`, and OpenTelemetry spans pass through `SafeSpanProcessor`.
3. **Explicit Endpoint Access**: Every controller action declares `[PublicEndpoint]`, `[RequireSignedIn]`, or `[RequireGaragePermission(...)]`, verified by reflection tests.
4. **Sign-Out & PWA Safety**: Service workers never cache `/api` responses (`ngsw-config.json`, `protected-api-worker.js`, `ngsw-bypass: true`). Signing out synchronously clears memory and storage before the network call.
5. **Sankrav Account**: One confidential Garage registration serves every front-end. Prepare both package feeds with `python3 eng/bootstrap-packages.py` before restore. Keep the five credentials (mounted files, or collected from Identity's Publisher when `GarageIdentity:Publisher` is set), the client certificate key and provider codes in the API. Only the API's receiver port accepts signed events and logout notices. In Dev, Garage and Identity communicate over public HTTPS addresses only: the web app forwards just those two paths from a separate public host name (`RECEIVER_ORIGIN`), and the API checks the credential and signature. Never publish the receiver port itself. Production's network is not decided yet, so agree it with the owner first. Preserve the 300-second status limit, immutable session MFA evidence and the Owner requirement. Use [the local HTTPS stack](src/backend/sankrav-garage/identity/garage-account-local.md) with a fresh database.

## Repository layout and common commands

Run commands from the repository root unless a command specifies another directory. The Bun workspace and lockfile are in `src/`; run `bun install --cwd src --frozen-lockfile` and keep generated `node_modules` under `src/`. Backend tests live in `src/backend/tests`, frontend browser tests in `src/frontend/tests`, and cross-platform test fixtures in `src/contracts`. Keep their references and CI path filters synchronized when moving files.

- Prepare the pinned feeds before backend and Docker builds with `python3 eng/bootstrap-packages.py`. Use `--verify-only` for an offline check.
- Build: `(cd src/backend && dotnet build Sankrav.Garage.slnx -c Release)`.
- Backend tests: `(cd src/backend && dotnet test --solution Sankrav.Garage.slnx -c Release --no-build)`; integration tests require Docker.
- Web: `bun run --cwd src lint:frontend`, `bun run --cwd src build:frontend`, `bun run --cwd src test:frontend`, and `bun run --cwd src test:e2e` (Playwright Chromium required).
- Delivery checks: `bash .github/scripts/test-delivery-contracts.sh`, and `bash .github/scripts/test-infrastructure.sh` for `infra/azure` (needs OpenTofu, no Azure access). See [Garage on Azure Dev](infra/azure/README.md) before changing infrastructure or deployment.
- Docker Compose files are in `src/backend/`; use the exact commands and private `.env` setup in [local account instructions](src/backend/sankrav-garage/identity/garage-account-local.md). The build context remains the repository root.

## Sankrav Identity dependency

[Sankrav Identity](https://github.com/chanakya-net/Sankrav.Identity) is the external account and authentication service. Garage does not implement an independent identity provider. The API consumes the pinned SDK from the verified local cache of the published GitHub packages and owns the confidential registration, credentials, session handling and private signed-event receiver. PWA and Android clients must never receive those credentials. Coordinate SDK, contract, registration, MFA and event changes with the Identity repository. Read [local integration](src/backend/sankrav-garage/identity/garage-account-local.md), [account operations](src/backend/sankrav-garage/identity/garage-account-operations.md), and the backend architecture before changing this boundary. Never expose credentials, private receiver routes, or token-bearing URLs in logs.

## Working practices

Preserve existing user changes and generated or ignored local files. Follow the component README and architecture guide before editing; run the checks relevant to changed components, and report checks that could not run. Keep CI workflows, Docker build contexts, deployment documentation, tests and configuration discovery consistent with repository moves. Do not deploy, migrate or delete persistent data merely to validate a local change. Use a fresh disposable database for the local Identity stack. Every database change must also work with the version that runs when it is released, because a rollback leaves the database as it is. Remove a column or table only when the version that runs no longer uses it.
