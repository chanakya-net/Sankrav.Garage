import fs from 'node:fs';
import path from 'node:path';
import type { ServerResponse, IncomingMessage } from 'node:http';
import type { Socket } from 'node:net';
import { isIP } from 'node:net';
import express from 'express';
import { createProxyMiddleware } from 'http-proxy-middleware';
import { isCustomerPage, isDocumentRoute, isPhotoUpload as isPhotoUploadPath } from './proxy-routes';

const port = Number(process.env['PORT'] ?? '4000');
const bindHost = process.env['WEB_BIND_HOST'] ?? '0.0.0.0';
const apiOrigin = process.env['API_ORIGIN']?.trim();
const publicUrl = process.env['PUBLIC_ORIGIN'] ? new URL(process.env['PUBLIC_ORIGIN']) : null;
if (publicUrl && (publicUrl.protocol !== 'https:' || publicUrl.href !== publicUrl.origin + '/')) {
  throw new Error('PUBLIC_ORIGIN must be an HTTPS origin');
}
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

function setForwardedHeaders(req: express.Request): boolean {
  // No access logger here. Never trust a caller's proxy chain or pass it on to the API.
  const peer = req.socket.remoteAddress;
  const edge = process.env['TRUSTED_EDGE'];
  const trusted = edge && (peer === edge || peer === '::ffff:' + edge);
  const forwarded = req.headers['x-forwarded-for'];
  for (const header of Object.keys(req.headers)) {
    if (header.startsWith('x-forwarded-') || header === 'forwarded') delete req.headers[header];
  }
  if (publicUrl) {
    if ((edge && !trusted) || req.headers.host?.toLowerCase() !== publicUrl.host) return false;
    req.headers['x-forwarded-host'] = publicUrl.host;
    req.headers['x-forwarded-proto'] = 'https';
  }
  if (trusted && typeof forwarded === 'string' && isIP(forwarded)) {
    req.headers['x-forwarded-for'] = forwarded;
  } else if (peer) {
    req.headers['x-forwarded-for'] = peer;
  }
  return true;
}

app.use((req, res, next) => {
  if (!setForwardedHeaders(req)) {
    res.status(400).end();
    return;
  }
  if (req.path.startsWith('/internal/')) {
    res.status(404).end();
    return;
  }
  // Customer pages under /d/ (documents) and /a/ (approvals) set their own strict no-JS CSP, Referrer-Policy and
  // X-Robots-Tag in the API.
  if (isCustomerPage(req.path)) {
    next();
    return;
  }
  res.setHeader('Content-Security-Policy', CONTENT_SECURITY_POLICY);
  res.setHeader('X-Content-Type-Options', 'nosniff');
  res.setHeader('X-Frame-Options', 'DENY');
  res.setHeader('Referrer-Policy', 'no-referrer');
  res.setHeader('Permissions-Policy', 'camera=(), microphone=(), geolocation=(self)');
  next();
});

/** Longer than the phone's own 90 s photo timeout, so the phone, not this proxy, decides when to give up. */
const PHOTO_UPLOAD_TIMEOUT_MS = 120_000;
const DOCUMENT_TIMEOUT_MS = 30_000;
const API_TIMEOUT_MS = 15_000;

// The default proxy failure message includes req.url, which can contain a callback code.
function proxyError(_error: Error, _request: IncomingMessage, response: ServerResponse | Socket): void {
  if ('writeHead' in response && !response.headersSent) {
    response.writeHead(502, { 'Cache-Control': 'no-store', 'Content-Type': 'text/plain' });
    response.end('Service unavailable');
  } else {
    response.destroy();
  }
}

if (apiOrigin) {
  const isPhotoUpload = (pathname: string, req: { method?: string }) => isPhotoUploadPath(pathname, req.method);
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      on: { error: proxyError },
      changeOrigin: !publicUrl,
      xfwd: false,
      proxyTimeout: PHOTO_UPLOAD_TIMEOUT_MS,
      timeout: PHOTO_UPLOAD_TIMEOUT_MS,
      pathFilter: (pathname, req) => isPhotoUpload(pathname, req),
    }),
  );
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      on: { error: proxyError },
      changeOrigin: !publicUrl,
      xfwd: false,
      proxyTimeout: DOCUMENT_TIMEOUT_MS,
      timeout: DOCUMENT_TIMEOUT_MS,
      pathFilter: (pathname, req) => !isPhotoUpload(pathname, req) && isDocumentRoute(pathname),
    }),
  );
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      on: { error: proxyError },
      changeOrigin: !publicUrl,
      xfwd: false,
      proxyTimeout: API_TIMEOUT_MS,
      timeout: API_TIMEOUT_MS,
      pathFilter: (pathname, req) =>
        (pathname.startsWith('/api/') || pathname === '/health') &&
        !isPhotoUpload(pathname, req) &&
        !isDocumentRoute(pathname),
    }),
  );
}

// Preserve the original manual-return document when Chrome ignores an automatic verified-link navigation.
// Manual links and direct visits get the normal fragment-blind fallback.
app.get('/app-return/:channel', (req, res, next) => {
  if (/^[a-z]{1,31}$/.test(req.params.channel) && req.headers.cookie?.split('; ').includes('__Secure-garage-auto=1')) {
    res.clearCookie('__Secure-garage-auto', { path: req.path, secure: true, sameSite: 'strict' });
    res.setHeader('Cache-Control', 'no-store');
    res.status(204).end();
    return;
  }
  next();
});

app.get('/.well-known/assetlinks.json', (_req, res) => {
  const packageName = process.env['ANDROID_PACKAGE'] ?? '';
  const fingerprints = (process.env['ANDROID_CERT_SHA256'] ?? '').split(',').map((v) => v.trim().toUpperCase());
  if (!/^com\.sankrav\.garage(?:\.staging|\.dev\.cloud)?$/.test(packageName) ||
      !fingerprints.every((fp) => /^(?:[A-F0-9]{2}:){31}[A-F0-9]{2}$/.test(fp))) {
    res.status(404).end();
    return;
  }
  res.json([{
    relation: ['delegate_permission/common.handle_all_urls'],
    target: { namespace: 'android_app', package_name: packageName, sha256_cert_fingerprints: fingerprints },
  }]);
});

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
  res.setHeader('Cache-Control', 'no-store');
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
