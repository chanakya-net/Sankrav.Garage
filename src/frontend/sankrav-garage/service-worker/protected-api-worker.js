/* Protected API isolation wrapper around Angular's generated service worker.
 * Guarantees /api requests, and the customer pages under /d/ (shared documents) and /a/ (approvals), never enter
 * or read from any service-worker cache.
 * Other origins (photo storage read links) are left to the browser as well: the worker's own fetch is
 * bound by connect-src 'self' and would fail with 504, and signed links must never be cached. */
self.addEventListener('fetch', (event) => {
  const url = new URL(event.request.url);
  if (
    url.origin !== self.location.origin ||
    url.pathname.startsWith('/api/') ||
    /^\/(?:sign-in|join|app-sign-in|app-return|app-open|auth\/logout-callback|two-step)(?:\/|$)/.test(url.pathname) ||
    url.pathname === '/d' ||
    url.pathname.startsWith('/d/') ||
    url.pathname === '/a' ||
    url.pathname.startsWith('/a/')
  ) {
    event.stopImmediatePropagation();
  }
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys().then((keys) =>
      Promise.all(
        keys
          .filter((key) => key.includes(':data:'))
          .map((key) => caches.delete(key)),
      ),
    ),
  );
});

/* Photo and note uploads after the app closes (Android Background Sync, "remember me" only).
 * It sends with fetch and never touches a cache. */
self.importScripts('./garage-background-sync.js');
self.importScripts('./ngsw-angular-worker.js');
