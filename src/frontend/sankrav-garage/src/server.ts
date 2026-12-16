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

const app = express();
app.disable('x-powered-by');

if (apiOrigin) {
  app.use(
    createProxyMiddleware({
      target: apiOrigin,
      changeOrigin: true,
      xfwd: true,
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
