# Sankrav Garage Frontend (PWA)

Installable Angular Progressive Web App built with Spartan UI (`@spartan-ng/brain`), Tailwind CSS v4, Lucide icons, and Transloco (all 9 supported languages).

For service-worker API isolation and shared-phone security invariants, read [architecture_doc/architecture.md](architecture_doc/architecture.md).

## Commands

Run using Bun (never `npm` or `yarn`):

```bash
# Development server
bun run --cwd src/frontend/sankrav-garage start

# Production PWA build (Angular + protected SW wrapper + Node /api proxy server)
bun run build:frontend

# Serve built production bundle behind Node proxy
API_ORIGIN=http://localhost:8080 PORT=4000 bun run --cwd src/frontend/sankrav-garage serve

# Unit tests (Vitest)
bun run test:frontend

# Lint (ESLint + Stylelint from repo root)
bun run lint:frontend

# Phone-width (360x800) Playwright E2E tests
bun x playwright test --config tests/frontend/e2e/playwright.config.ts
```

## Proxy Server Environment Variables (`src/server.ts`)

| Variable | Purpose | Default |
| --- | --- | --- |
| `API_ORIGIN` | Upstream Garage API origin proxied for `/api/**`, the customer pages `/d/**` and `/a/**`, and `/health` | unset (static only) |
| `PHOTO_STORAGE_ORIGIN` | Photo blob storage origin added to CSP `img-src` so short-lived photo links load (for example `https://<account>.blob.core.windows.net`, or `http://localhost:10010` for Azurite). Anything that is not an http(s) origin is ignored. | unset (no photo origin) |
| `PORT` | HTTP listen port | `4000` |
| `WEB_BIND_HOST` | Bind interface | `0.0.0.0` |
