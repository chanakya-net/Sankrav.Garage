# Sankrav Garage PWA

Use the standalone server for simulated API responses. For real sign-in follow the
[local HTTPS guide](../../backend/sankrav-garage/identity/garage-account-local.md).
Keep Identity credentials in the API. See [frontend decisions and acceptance checks](architecture_doc/architecture.md).

## Creating a workshop

Test on a shared phone. Tap **Create workshop** once, complete Account verification in the same tab and
save any recovery codes privately. Confirm the workshop opens once. Repeat with cancellation and verify
the details remain editable until sign-out.

## Commands

Run using Bun (never `npm` or `yarn`):

```bash
# Development server
bun run --cwd src/frontend/sankrav-garage start

# Production PWA build (Angular + protected SW wrapper + Node /api proxy server)
bun run --cwd src build:frontend

# Serve built production bundle behind Node proxy
API_ORIGIN=http://localhost:8080 PORT=4000 bun run --cwd src/frontend/sankrav-garage serve

# Unit tests (Vitest)
bun run --cwd src test:frontend

# Lint (ESLint + Stylelint from repo root)
bun run --cwd src lint:frontend

# Phone-width (360x800) Playwright E2E tests
bun run --cwd src test:e2e
```

## Device and proxy checks

Use HTTPS or localhost forwarding for phone photo tests. Plain LAN HTTP lacks the required secure context.
Test at 360 × 800 with touch targets of at least 44 px. Verify translations in all supported locales.

Terminate TLS at the edge, set the exact `PUBLIC_ORIGIN` and restrict `TRUSTED_EDGE` to the proxies you
control. Disable query logging on sign-in and callback paths. Set `PHOTO_STORAGE_ORIGIN` to the storage
origin only. Check API reachability independently of the web health probe.

Dev exposes only Identity's two signed delivery routes on a separate HTTPS receiver host. Confirm the
ordinary host rejects internal routes and the receiver rejects unrelated paths. Agree the production
network boundary with the owner before changing it.

For Android verified links, configure the package ID and signing certificate fingerprint for that origin.
Allow both fingerprints during key rotation.
