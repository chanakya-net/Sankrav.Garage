/* Protected API isolation wrapper around Angular's generated service worker.
 * Guarantees /api requests never enter or read from any service-worker cache. */
self.addEventListener('fetch', (event) => {
  const url = new URL(event.request.url);
  if (url.origin === self.location.origin && url.pathname.startsWith('/api/')) {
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

self.importScripts('./ngsw-angular-worker.js');
