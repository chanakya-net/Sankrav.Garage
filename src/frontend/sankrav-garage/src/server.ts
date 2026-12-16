import fs from 'node:fs';
import path from 'node:path';
import express from 'express';
import { createProxyMiddleware } from 'http-proxy-middleware';

const port = Number(process.env['PORT'] ?? '4000');
const bindHost = process.env['WEB_BIND_HOST'] ?? '0.0.0.0';
const apiOrigin = process.env['API_ORIGIN']?.trim();
const browserDir = path.resolve('dist/sankrav-garage/browser');
const indexPath = path.join(browserDir, 'index.html');
const indexHtml = fs.readFileSync(indexPath, 'utf8');

const NO_CACHE_PATHS = new Set([
  '/',
  '/index.html',
  '/manifest.webmanifest',
  '/ngsw.json',
  '/ngsw-worker.js',
  '/ngsw-angular-worker.js',
  '/garage-background-sync.js',
  '/favicon.ico',
]);

// Photos are read straight from private blob storage through short-lived links, so the storage origin
// (Azure, or Azurite locally) must be allowed for images. blob: shows photos still waiting on the phone.
const photoStorageOrigin = toOrigin(process.env['PHOTO_STORAGE_ORIGIN']);

const CONTENT_SECURITY_POLICY = [
  "default-src 'self'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline'",
  ['img-src', "'self'", 'data:', 'blob:', photoStorageOrigin].filter(Boolean).join(' '),
  "font-src 'self'",
  "connect-src 'self'",
  "frame-ancestors 'none'",
  "base-uri 'self'",
  "form-action 'self'",
  "object-src 'none'",
].join('; ');

const app = express();
app.disable('x-powered-by');

app.use((_req, res, next) => {
  res.setHeader('Content-Security-Policy', CONTENT_SECURITY_POLICY);
  res.setHeader('X-Content-Type-Options', 'nosniff');
  res.setHeader('X-Frame-Options', 'DENY');
  res.setHeader('Referrer-Policy', 'strict-origin-when-cross-origin');
  res.setHeader('Permissions-Policy', 'camera=(), microphone=(), geolocation=(self)');
  next();
});

if (apiOrigin) {
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      changeOrigin: true,
      xfwd: true,
      proxyTimeout: 15_000,
      timeout: 15_000,
      pathFilter: (pathname: string) => pathname.startsWith('/api/') || pathname === '/health',
    }),
  );
}

app.use(
  express.static(browserDir, {
    maxAge: '1y',
    setHeaders: (res, filePath) => {
      const rel = `/${path.relative(browserDir, filePath).replaceAll(path.sep, '/')}`;
      if (NO_CACHE_PATHS.has(rel) || rel.startsWith('/assets/') || rel.startsWith('/icons/')) {
        res.setHeader('Cache-Control', 'no-cache');
      }
    },
  }),
);

app.use((_req, res) => {
  res.setHeader('Cache-Control', 'no-cache');
  res.type('html').send(indexHtml);
});

app.listen(port, bindHost);

/** Only an http(s) origin is accepted; anything else is ignored so it cannot widen the policy. */
function toOrigin(value: string | undefined): string | null {
  if (!value?.trim()) {
    return null;
  }

  try {
    const url = new URL(value.trim());
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.origin : null;
  } catch {
    return null;
  }
}
