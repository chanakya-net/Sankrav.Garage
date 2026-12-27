# Garage contribution rules

Read the relevant guides before editing. Use the source for implementation details.

| Working in | Read first | Architecture & invariants |
| --- | --- | --- |
| `src/backend/sankrav-garage/` | [Backend README](src/backend/sankrav-garage/README.md) | [Backend Architecture](src/backend/sankrav-garage/architecture_doc/architecture.md) |
| `src/frontend/sankrav-garage/` | [Frontend README](src/frontend/sankrav-garage/README.md) | [Frontend Architecture](src/frontend/sankrav-garage/architecture_doc/architecture.md) |
| `src/mobile/android/` | [Mobile README](src/mobile/README.md) | [Mobile Architecture](src/mobile/architecture_doc/architecture.md) |

## Changes and checks

- Use Bun only. Keep dependencies under `src/`. Follow [build and test](README.md#build-and-test), run checks for affected components and report any skipped checks. Prepare packages before backend or Docker builds.
- Keep tests, shared fixtures, CI filters, Docker build contexts and configuration discovery in sync when moving files.
- Read [Azure Dev](infra/azure/README.md) before deployment or infrastructure changes. Run `bash .github/scripts/test-delivery-contracts.sh` and, for Azure changes, `bash .github/scripts/test-infrastructure.sh` with OpenTofu offline.

## Security boundaries

- Force row-level security for workshop data. Scope settings to the transaction. Deny schema changes and RLS bypass to the runtime role.
- Require explicit access decisions on every endpoint. Redact errors, logs and traces, including token-bearing URLs, private receiver routes and credentials.
- Keep API responses out of service worker caches. Clear local state before contacting the server on sign-out.
- Coordinate SDK, contract, registration, MFA and event changes with Identity. Read [local setup](src/backend/sankrav-garage/identity/garage-account-local.md) and [account operations](src/backend/sankrav-garage/identity/garage-account-operations.md). Keep one confidential registration and all credentials, certificate keys and provider codes in the API. Preserve the 300-second status limit, immutable session MFA evidence and the Owner requirement.
- In Dev use public HTTPS between Garage and Identity. Forward only signed events and logout notices through the separate receiver host. Verify credentials and signatures. Never publish the API receiver port. Agree production networking with the owner first.

## Working practices

Preserve user changes and generated or ignored files. Never deploy, migrate or delete persistent data just to validate a local change. Use a disposable database for local Identity work. Rollbacks leave the schema in place, so test compatibility with the running version and defer drops until it no longer needs the data.
