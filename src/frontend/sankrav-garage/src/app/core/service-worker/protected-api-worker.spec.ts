import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';

describe('protected-api-worker.js safety contract', () => {
  it('bypasses Angular service worker for /api and purges any :data: caches on activate', async () => {
    const workerPath = path.resolve(process.cwd(), 'service-worker/protected-api-worker.js');
    const source = fs.readFileSync(workerPath, 'utf8');

    const listeners: Record<string, ((event: unknown) => void)[]> = {};
    const importedScripts: string[] = [];
    const deletedCaches: string[] = [];

    const importScripts = (script: string) => {
      importedScripts.push(script);
    };
    const sandbox = {
      self: {
        location: { origin: 'https://garage.example' },
        importScripts,
        addEventListener: (type: string, fn: (event: unknown) => void) => {
          listeners[type] = [...(listeners[type] ?? []), fn];
        },
      },
      caches: {
        keys: async () => ['ngsw:1:data:dynamic:api', 'ngsw:1:assets:app:cache'],
        delete: async (key: string) => {
          deletedCaches.push(key);
          return true;
        },
      },
      URL,
    };

    vm.runInNewContext(source, sandbox);
    // The background uploader loads first so its sync listener is registered before Angular's worker.
    expect(importedScripts).toEqual(['./garage-background-sync.js', './ngsw-angular-worker.js']);
    expect(listeners['fetch']?.length).toBe(1);
    expect(listeners['activate']?.length).toBe(1);

    // Same-origin /api/ stops immediate propagation so NGSW never intercepts or caches it
    let apiStopped = false;
    let apiResponded = false;
    listeners['fetch'][0]({
      request: { url: 'https://garage.example/api/workshops/w1/members' },
      stopImmediatePropagation: () => {
        apiStopped = true;
      },
      respondWith: () => {
        apiResponded = true;
      },
    });
    expect(apiStopped).toBe(true);
    expect(apiResponded).toBe(false);

    for (const path of ['/join#handoff', '/app-sign-in?attempt=test', '/app-return/android#proof', '/sign-in?complete=1']) {
      const stopImmediatePropagation = vi.fn();
      listeners['fetch'][0]({ request: { url: 'https://garage.example' + path }, stopImmediatePropagation });
      expect(stopImmediatePropagation).toHaveBeenCalledOnce();
    }

    // Static assets still flow through to NGSW
    let staticStopped = false;
    listeners['fetch'][0]({
      request: { url: 'https://garage.example/assets/i18n/en-IN.json' },
      stopImmediatePropagation: () => {
        staticStopped = true;
      },
    });
    expect(staticStopped).toBe(false);

    // Activate purges any :data: cache while keeping :assets: caches
    const waitPromises: Promise<unknown>[] = [];
    listeners['activate'][0]({
      waitUntil: (p: Promise<unknown>) => {
        waitPromises.push(p);
      },
    });
    await Promise.all(waitPromises);
    expect(deletedCaches).toEqual(['ngsw:1:data:dynamic:api']);
  });
});

describe('protected-api-worker.js and photo storage links', () => {
  it('leaves other origins to the browser, so signed photo links are never cached or blocked by connect-src', () => {
    const source = fs.readFileSync(path.resolve(process.cwd(), 'service-worker/protected-api-worker.js'), 'utf8');
    const fetchListeners: ((event: unknown) => void)[] = [];
    const sandbox = {
      self: {
        location: { origin: 'https://garage.example' },
        importScripts: () => undefined,
        addEventListener: (type: string, fn: (event: unknown) => void) => {
          if (type === 'fetch') {
            fetchListeners.push(fn);
          }
        },
      },
      URL,
    };
    vm.runInNewContext(source, sandbox);

    let stopped = false;
    fetchListeners[0]?.({
      request: { url: 'https://garagephotos.blob.core.windows.net/garage-photos/w/j/p.preview?sig=x' },
      stopImmediatePropagation: () => {
        stopped = true;
      },
    });
    expect(stopped).toBe(true);
  });

  it('bypasses Angular service worker for public /d/ document links so revoked links are never cached', () => {
    const source = fs.readFileSync(path.resolve(process.cwd(), 'service-worker/protected-api-worker.js'), 'utf8');
    const fetchListeners: ((event: unknown) => void)[] = [];
    const sandbox = {
      self: {
        location: { origin: 'https://garage.example' },
        importScripts: () => undefined,
        addEventListener: (type: string, fn: (event: unknown) => void) => {
          if (type === 'fetch') {
            fetchListeners.push(fn);
          }
        },
      },
      URL,
    };
    vm.runInNewContext(source, sandbox);

    let stopped = false;
    fetchListeners[0]?.({
      request: { url: 'https://garage.example/d/secret-token-123456' },
      stopImmediatePropagation: () => {
        stopped = true;
      },
    });
    expect(stopped).toBe(true);
  });

});

describe('protected-api-worker.js and customer approval pages', () => {
  it('bypasses Angular service worker for customer approval pages under /a/ and keeps them out of navigation', () => {
    const source = fs.readFileSync(path.resolve(process.cwd(), 'service-worker/protected-api-worker.js'), 'utf8');
    const fetchListeners: ((event: unknown) => void)[] = [];
    const sandbox = {
      self: {
        location: { origin: 'https://garage.example' },
        importScripts: () => undefined,
        addEventListener: (type: string, fn: (event: unknown) => void) => {
          if (type === 'fetch') {
            fetchListeners.push(fn);
          }
        },
      },
      URL,
    };
    vm.runInNewContext(source, sandbox);

    let stopped = false;
    fetchListeners[0]?.({
      request: { url: 'https://garage.example/a/approval-token-123456' },
      stopImmediatePropagation: () => {
        stopped = true;
      },
    });
    expect(stopped).toBe(true);

    const ngsw = JSON.parse(fs.readFileSync(path.resolve(process.cwd(), 'ngsw-config.json'), 'utf8')) as {
      navigationUrls: string[];
    };
    expect(ngsw.navigationUrls).toContain('!/a/**');
  });
});

describe('production CSP stylesheet safety', () => {
  it('disables inlineCritical CSS optimization in angular.json so strict script-src CSP never blocks styles', () => {
    const angularJsonPath = path.resolve(process.cwd(), 'angular.json');
    const config = JSON.parse(fs.readFileSync(angularJsonPath, 'utf8')) as {
      projects: {
        'sankrav-garage': {
          architect: {
            build: {
              configurations: {
                production: { optimization?: { styles?: { inlineCritical?: boolean } } };
              };
            };
          };
        };
      };
    };
    const inlineCritical =
      config.projects['sankrav-garage'].architect.build.configurations.production.optimization?.styles?.inlineCritical;
    expect(inlineCritical).toBe(false);
  });
});
