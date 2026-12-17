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

app.use((req, res, next) => {
  // Public document routes under /d/ set their own strict no-JS CSP, Referrer-Policy and X-Robots-Tag in the API.
  if (req.path === '/d' || req.path.startsWith('/d/')) {
    next();
    return;
  }
  res.setHeader('Content-Security-Policy', CONTENT_SECURITY_POLICY);
  res.setHeader('X-Content-Type-Options', 'nosniff');
  res.setHeader('X-Frame-Options', 'DENY');
  res.setHeader('Referrer-Policy', 'strict-origin-when-cross-origin');
  res.setHeader('Permissions-Policy', 'camera=(), microphone=(), geolocation=(self)');
  next();
});

/** PUT /api/jobs/{jobId}/photos/{photoId}: up to 2 MB, which takes 25–60 s on a slow 2G/3G uplink. */
const PHOTO_UPLOAD_PATH = /^\/api\/jobs\/[^/]+\/photos\/[^/]+$/;
/** Longer than the phone's own 90 s photo timeout, so the phone, not this proxy, decides when to give up. */
const PHOTO_UPLOAD_TIMEOUT_MS = 120_000;
const DOCUMENT_TIMEOUT_MS = 30_000;
const API_TIMEOUT_MS = 15_000;

if (apiOrigin) {
  const isPhotoUpload = (pathname: string, req: { method?: string }) =>
    req.method === 'PUT' && PHOTO_UPLOAD_PATH.test(pathname);
  const isDocumentRoute = (pathname: string) =>
    pathname === '/d' ||
    pathname.startsWith('/d/') ||
    (pathname.startsWith('/api/') && (pathname.includes('/documents') || pathname.endsWith('/pdf')));
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      changeOrigin: true,
      xfwd: true,
      proxyTimeout: PHOTO_UPLOAD_TIMEOUT_MS,
      timeout: PHOTO_UPLOAD_TIMEOUT_MS,
      pathFilter: (pathname, req) => isPhotoUpload(pathname, req),
    }),
  );
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      changeOrigin: true,
      xfwd: true,
      proxyTimeout: DOCUMENT_TIMEOUT_MS,
      timeout: DOCUMENT_TIMEOUT_MS,
      pathFilter: (pathname, req) => !isPhotoUpload(pathname, req) && isDocumentRoute(pathname),
    }),
  );
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      changeOrigin: true,
      xfwd: true,
      proxyTimeout: API_TIMEOUT_MS,
      timeout: API_TIMEOUT_MS,
      pathFilter: (pathname, req) =>
        (pathname.startsWith('/api/') || pathname === '/health') &&
        !isPhotoUpload(pathname, req) &&
        !isDocumentRoute(pathname),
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
