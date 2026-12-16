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
  '/favicon.ico',
]);

const CONTENT_SECURITY_POLICY = [
  "default-src 'self'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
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
  res.setHeader('Permissions-Policy', 'camera=(), microphone=(), geolocation=()');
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
