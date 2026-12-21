import { readRememberedSession, writeRememberedSession } from '../auth/remembered-session.store';
import type { StoredAuthSession } from '../auth/session-record';
import { finishIntakePhotos } from './intake-photos';
import { fetchTransport } from './fetch-transport';
import { withMemoryFallback } from './memory-fallback.store';
import { type OutboxTransport, type SendResult, WorkNotifier, backoffMs, classify, drainOutbox } from './outbox-sender';
import { indexedDbOutbox } from './outbox.store';
import { FILES, OWNER, deferred, memoryLocks, noteItem, photoItem } from './outbox.testing';
import { WorkerSession } from './worker-session';

const ok: SendResult = { status: 201, body: {} };

async function seed(count: number): Promise<void> {
  for (let i = 1; i <= count; i++) {
    await indexedDbOutbox.add(photoItem(`p${i}`), FILES);
  }
}

/** A server that answers when told to, and records how many requests were open at once. */
function heldServer() {
  let open = 0;
  let peak = 0;
  const calls: string[] = [];
  const pending: (() => void)[] = [];
  let answering = false;
  const transport: OutboxTransport = {
    send: async (item) => {
      calls.push(item.id);
      open++;
      peak = Math.max(peak, open);
      // Each answer takes a moment, so later sends overlap with earlier ones.
      await new Promise<void>((resolve) => (answering ? setTimeout(resolve, 5) : pending.push(resolve)));
      open--;
      return ok;
    },
  };
  /** From now on the server answers every request, the held ones first. */
  const releaseAll = async () => {
    answering = true;
    pending.splice(0).forEach((resolve) => resolve());
  };
  return { transport, calls, peak: () => peak, releaseAll };
}

describe('Phone queue: storage', () => {
  it('keeps staged intake photos private until confirmation and clears abandoned drafts on sign-out', async () => {
    const draft = photoItem('p1', { jobId: 'intake:key', state: 'draft' });
    await indexedDbOutbox.add(draft, FILES);
    await indexedDbOutbox.add({ ...draft, id: 'p2', owner: 'u2:w1', userId: 'u2' }, FILES);
    await indexedDbOutbox.add({ ...draft, id: 'p3', jobId: 'intake:other' }, FILES);
    const send = vi.fn(async () => ok);
    await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send } }, true);
    expect(send).not.toHaveBeenCalled();

    await finishIntakePhotos(OWNER, draft.jobId, 'confirmed');
    expect(await indexedDbOutbox.get('p1')).toMatchObject({ jobId: 'confirmed', state: 'waiting' });
    expect((await indexedDbOutbox.get('p2'))?.state).toBe('draft');
    expect((await indexedDbOutbox.get('p3'))?.state).toBe('draft');
    await finishIntakePhotos(OWNER, 'intake:other');
    expect(await indexedDbOutbox.files('p3')).toBeNull();
    expect(await indexedDbOutbox.files('p2')).not.toBeNull();
    await finishIntakePhotos(null);
    expect(await indexedDbOutbox.files('p2')).toBeNull();
    expect(await indexedDbOutbox.files('p1')).not.toBeNull();
  });

  it('keeps items per person and workshop, with the photo bytes stored apart', async () => {
    await indexedDbOutbox.add(photoItem('p1'), FILES);
    await indexedDbOutbox.add({ ...photoItem('p2'), owner: 'u2:w1', userId: 'u2' }, FILES);
    expect((await indexedDbOutbox.list(OWNER)).map((i) => i.id)).toEqual(['p1']);
    expect(await indexedDbOutbox.countByUser('u2')).toBe(1);
    const stored = await indexedDbOutbox.files('p1');
    expect(new Uint8Array(stored?.photo ?? new ArrayBuffer(0))).toEqual(new Uint8Array([1, 2, 3]));
    await indexedDbOutbox.remove('p1');
    expect(await indexedDbOutbox.files('p1')).toBeNull();
    expect(await indexedDbOutbox.get('p1')).toBeNull();
  });

  it('keeps an item in memory and still sends it when the phone refuses to store it', async () => {
    const refused = { ...indexedDbOutbox, add: () => Promise.reject(new DOMException('full', 'QuotaExceededError')) };
    const onFallback = vi.fn();
    const store = withMemoryFallback(refused, onFallback);
    await store.add(photoItem('p1'), FILES);
    expect(onFallback).toHaveBeenCalledOnce();
    const send = vi.fn(async () => ok);
    const result = await drainOutbox(OWNER, { store, transport: { send } });
    expect(send).toHaveBeenCalledOnce();
    expect(result.sent).toBe(1);
    expect(await store.list(OWNER)).toEqual([]);
  });
});

describe('Phone queue: sending', () => {
  it('sends 2 at once by default and never more than 3, even on a fast network', async () => {
    await seed(9);
    const server = heldServer();
    const run = drainOutbox(OWNER, { store: indexedDbOutbox, transport: server.transport, network: () => ({ effectiveType: '4g' }) });
    await vi.waitFor(() => expect(server.calls.length).toBe(2));
    await server.releaseAll();
    const result = await run;
    expect(server.peak()).toBeLessThanOrEqual(3);
    expect(result.limitTrace).toEqual([2, 3]);
    expect(result.sent).toBe(9);
  });

  it('drops to one at a time after a timeout, and uses one on 2G or data saver', async () => {
    await seed(4);
    let first = true;
    const timeoutThenOk: OutboxTransport = {
      send: async () => {
        if (first) {
          first = false;
          return { status: 0, reason: 'timeout' };
        }
        return ok;
      },
    };
    const result = await drainOutbox(OWNER, { store: indexedDbOutbox, transport: timeoutThenOk });
    // Down to 1 after the timeout, back to 2 after three successes in a row.
    expect(result.limitTrace).toEqual([2, 1, 2]);
    expect(result.waiting).toBe(1);
    const slow = await drainOutbox('nobody', { store: indexedDbOutbox, transport: timeoutThenOk, network: () => ({ saveData: true }) });
    expect(slow.limitTrace).toEqual([1]);
  });

  it('never sends one item twice when two tabs, or a tab and the service worker, drain together', async () => {
    await seed(6);
    const locks = memoryLocks();
    const server = heldServer();
    const deps = { store: indexedDbOutbox, transport: server.transport, lock: locks.itemLock };
    const runs = Promise.all([drainOutbox(OWNER, deps), drainOutbox(OWNER, deps)]);
    await vi.waitFor(() => expect(server.calls.length).toBeGreaterThan(0));
    await server.releaseAll();
    const [a, b] = await runs;
    expect(a.sent + b.sent).toBe(6);
    expect(new Set(server.calls).size).toBe(server.calls.length);
  });

});

describe('Phone queue: what happens to an item', () => {
  it('keeps an item Waiting while it is being sent, so a reload or a closed app sends it again', async () => {
    await seed(1);
    const hang = deferred<SendResult>();
    void drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: () => hang.promise } });
    await new Promise((r) => setTimeout(r, 10));
    expect((await indexedDbOutbox.get('p1'))?.state).toBe('waiting');
    const afterReload = vi.fn(async () => ok);
    await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: afterReload } });
    expect(afterReload).toHaveBeenCalledOnce();
  });

  it('stops on a 401 or a sign-out and leaves everything Waiting', async () => {
    await seed(5);
    const send = vi.fn(async (): Promise<SendResult> => ({ status: 401, body: null }));
    const result = await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send } });
    expect(result.stoppedBy).toBe('signed-out');
    expect(send.mock.calls.length).toBeLessThanOrEqual(2);
    expect((await indexedDbOutbox.list(OWNER)).every((i) => i.state === 'waiting')).toBe(true);

    let signedOut = false;
    const sendThenSignOut = vi.fn(async () => {
      signedOut = true;
      return ok;
    });
    const stopped = await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: sendThenSignOut }, shouldStop: () => signedOut });
    expect(sendThenSignOut.mock.calls.length).toBeLessThanOrEqual(2);
    expect(stopped.stoppedBy).toBe('signed-out');
  });

  it('marks refused files Failed with the reason, and retries server trouble with back-off', async () => {
    expect(classify({ status: 400, body: { code: 'Photo.MetadataPresent' } })).toEqual({ kind: 'failed', code: 'Photo.MetadataPresent' });
    expect(classify({ status: 409, body: { code: 'Photo.LimitReached' } })).toEqual({ kind: 'failed', code: 'Photo.LimitReached' });
    expect(classify({ status: 413, body: null })).toEqual({ kind: 'failed', code: 'http-413' });
    expect(classify({ status: 400, body: { code: 'Photo.BodyIncomplete' } }).kind).toBe('retry');
    expect(classify({ status: 503, body: { code: 'Photo.StorageUnavailable' } }).kind).toBe('retry');
    expect(classify({ status: 409, body: { code: 'Concurrency.Conflict' } })).toEqual({ kind: 'retry', timedOut: false });
    expect(classify({ status: 0, reason: 'network' })).toEqual({ kind: 'retry', timedOut: false });
    expect([1, 2, 3, 4, 9].map(backoffMs)).toEqual([10_000, 30_000, 120_000, 600_000, 600_000]);

    await indexedDbOutbox.add(photoItem('p1'), FILES);
    await indexedDbOutbox.add(noteItem('n2'), null);
    const answers: Record<string, SendResult> = {
      p1: { status: 400, body: { code: 'Photo.InvalidFile' } },
      n2: { status: 503, body: null },
    };
    await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: async (item) => answers[item.id] }, now: () => 1_000 });
    expect(await indexedDbOutbox.get('p1')).toMatchObject({ state: 'failed', failure: 'Photo.InvalidFile' });
    expect(await indexedDbOutbox.get('n2')).toMatchObject({ state: 'waiting', attempts: 1, nextAttemptAt: 11_000 });
    const notDue = vi.fn(async () => ok);
    await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: notDue }, now: () => 5_000 });
    expect(notDue).not.toHaveBeenCalled();
    await drainOutbox(OWNER, { store: indexedDbOutbox, transport: { send: notDue }, now: () => 5_000 }, true);
    expect(notDue).toHaveBeenCalledOnce();
  });
});

const session = (overrides: Partial<StoredAuthSession> = {}): StoredAuthSession => ({
  accessToken: 'old-access',
  refreshToken: 'old-refresh',
  expiresAt: '2000-01-01T00:00:00Z',
  refreshTokenExpiresAt: '2099-01-01T00:00:00Z',
  sessionId: 's1',
  rememberMe: true,
  user: { id: 'u1', displayName: 'Asha', email: 'a@g.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Adviser', memberId: 'm1' },
  workshops: [],
  ...overrides,
});
const refreshed = { ...session(), accessToken: 'new-access', refreshToken: 'new-refresh', expiresAt: '2099-01-01T00:00:00Z' };

function workerSession(fetcher: typeof fetch, locks = memoryLocks()) {
  const announce = vi.fn();
  const ws = new WorkerSession({ read: readRememberedSession, write: writeRememberedSession, fetch: fetcher, locks, announce });
  return { ws, announce };
}

describe('Service worker session', () => {
  it('refreshes once when the page and the service worker both find the token expired', async () => {
    await writeRememberedSession(session());
    const locks = memoryLocks();
    const fetcher = vi.fn(
      async () => new Response(JSON.stringify(refreshed), { status: 200, headers: { 'content-type': 'application/json' } }),
    );
    const a = workerSession(fetcher as unknown as typeof fetch, locks);
    const b = workerSession(fetcher as unknown as typeof fetch, locks);
    const tokens = await Promise.all([a.ws.accessToken('u1'), b.ws.accessToken('u1')]);
    expect(tokens).toEqual(['new-access', 'new-access']);
    expect(fetcher).toHaveBeenCalledOnce();
    expect((await readRememberedSession())?.refreshToken).toBe('new-refresh');
    expect(a.announce.mock.calls.length + b.announce.mock.calls.length).toBe(1);
  });

  it('keeps the worker upload retryable on a status outage without consuming credentials', async () => {
    await writeRememberedSession(session());
    const fetcher = vi.fn(async () => new Response(null, { status: 503 }));
    const { ws, announce } = workerSession(fetcher);
    expect((await fetchTransport(ws, 'u1', fetcher).send(photoItem('p1'), FILES)).status).toBe(503);
    expect((await readRememberedSession())?.refreshToken).toBe('old-refresh');
    expect(fetcher).toHaveBeenCalledOnce();
    expect(announce).not.toHaveBeenCalled();
  });

  it('never uses a switched workshop token and reschedules worker network failures', async () => {
    await writeRememberedSession(session());
    const fetcher = vi.fn(async () => {
      throw new Error('network');
    });
    const { ws } = workerSession(fetcher);
    const transport = fetchTransport(ws, 'u1', fetcher);
    expect((await transport.send(photoItem('p1', { workshopId: 'w2' }), FILES)).status).toBe(401);
    expect(fetcher).not.toHaveBeenCalled();
    expect((await transport.send(photoItem('p1'), FILES)).status).toBe(503);
    ws.clear();
    expect(ws.paused).toBe(false);
  });

});

describe('Revoked worker sessions', () => {
  it('never signs anyone out or brings a signed-out session back', async () => {
    await writeRememberedSession(session());
    const refused = workerSession((async () => new Response('{}', { status: 401 })) as unknown as typeof fetch);
    expect(await refused.ws.accessToken('u1')).toBeNull();
    expect(await readRememberedSession()).not.toBeNull();

    const gate = deferred<Response>();
    const slow = workerSession((() => gate.promise) as unknown as typeof fetch);
    const pending = slow.ws.accessToken('u1');
    await new Promise((r) => setTimeout(r, 5));
    slow.ws.clear();
    gate.resolve(new Response(JSON.stringify(refreshed), { status: 200 }));
    expect(await pending).toBeNull();
    expect((await readRememberedSession())?.refreshToken).toBe('old-refresh');
    expect(await slow.ws.accessToken('u1')).toBeNull();
  });

  it('refreshes after a 401 on an upload and sends again with the new token', async () => {
    await writeRememberedSession(session({ expiresAt: '2099-01-01T00:00:00Z' }));
    const seen: string[] = [];
    const fetcher = (async (url: string, init?: RequestInit) => {
      if (url === '/api/auth/refresh') {
        return new Response(JSON.stringify(refreshed), { status: 200 });
      }
      const auth = (init?.headers as Record<string, string>)['Authorization'];
      seen.push(auth);
      return new Response(JSON.stringify({ id: 'p1' }), {
        status: auth === 'Bearer new-access' ? 201 : 401,
        headers: { 'content-type': 'application/json' },
      });
    }) as unknown as typeof fetch;
    const { ws } = workerSession(fetcher);
    const result = await fetchTransport(ws, 'u1', fetcher).send(photoItem('p1'), FILES);
    expect(result.status).toBe(201);
    expect(seen).toEqual(['Bearer old-access', 'Bearer new-access']);
  });

  it('has nothing to send with when there is no "remember me" session', async () => {
    const fetcher = vi.fn();
    const { ws } = workerSession(fetcher as unknown as typeof fetch);
    expect(await ws.accessToken('u1')).toBeNull();
    const result = await fetchTransport(ws, 'u1', fetcher as unknown as typeof fetch).send(photoItem('p1'), FILES);
    expect(result.status).toBe(401);
    expect(fetcher).not.toHaveBeenCalled();
  });
});

describe('Phone queue: review fixes', () => {
  it('starts a photo saved during a run in a free slot, without waiting for the one in flight', async () => {
    await seed(1);
    const server = heldServer();
    const more = new WorkNotifier();
    const run = drainOutbox(OWNER, { store: indexedDbOutbox, transport: server.transport, moreWork: () => more.wait() });
    await vi.waitFor(() => expect(server.calls).toEqual(['p1']));
    await indexedDbOutbox.add(photoItem('p2'), FILES);
    more.notify();
    await vi.waitFor(() => expect(server.calls).toEqual(['p1', 'p2']));
    await server.releaseAll();
    expect((await run).sent).toBe(2);
  });

  it('never writes one person\'s refreshed tokens over someone who signed in meanwhile', async () => {
    await writeRememberedSession(session());
    const gate = deferred<Response>();
    const slow = workerSession((() => gate.promise) as unknown as typeof fetch);
    const pending = slow.ws.accessToken('u1');
    await new Promise((r) => setTimeout(r, 5));
    const ravi = session({ user: { ...session().user, id: 'u2' }, sessionId: 's2', refreshToken: 'ravi-refresh' });
    await writeRememberedSession(ravi);
    gate.resolve(new Response(JSON.stringify(refreshed), { status: 200 }));
    expect(await pending).toBeNull();
    expect((await readRememberedSession())?.refreshToken).toBe('ravi-refresh');
  });

  it('reports a sign-out seen during the last upload as a stop, so the background run is not retried', async () => {
    await seed(1);
    let signedOut = false;
    const failsAfterSignOut: OutboxTransport = {
      send: async () => {
        signedOut = true;
        return { status: 503, body: null };
      },
    };
    const result = await drainOutbox(OWNER, { store: indexedDbOutbox, transport: failsAfterSignOut, shouldStop: () => signedOut });
    expect(result.waiting).toBe(1);
    expect(result.stoppedBy).toBe('signed-out');
  });
});
