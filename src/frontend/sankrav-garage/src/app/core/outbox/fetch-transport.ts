import type { OutboxFiles, OutboxItem } from './outbox.model';
import { type OutboxTransport, type SendResult, photoForm, sendPath, sendTimeoutMs } from './outbox-sender';
import type { WorkerSession } from './worker-session';

/** Service-worker transport: fetch with the IndexedDB session; on a 401 refresh once and try again. */
export function fetchTransport(session: WorkerSession, userId: string, fetcher: typeof fetch): OutboxTransport {
  const attempt = async (item: OutboxItem, files: OutboxFiles | null, token: string): Promise<SendResult> => {
    const { method, url } = sendPath(item);
    const body =
      item.kind === 'photo' && files
        ? photoForm(item, files)
        : JSON.stringify({ noteId: item.id, body: item.kind === 'note' ? item.body : '' });
    const headers: Record<string, string> = { Authorization: `Bearer ${token}`, 'ngsw-bypass': 'true' };
    if (item.kind === 'note') {
      headers['Content-Type'] = 'application/json';
    }
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), sendTimeoutMs(item));
    try {
      const response = await fetcher(url, {
        method,
        body,
        headers,
        signal: controller.signal,
        cache: 'no-store',
        credentials: 'same-origin',
      });
      return { status: response.status, body: await readBody(response) };
    } catch {
      return { status: 0, reason: controller.signal.aborted ? 'timeout' : 'network' };
    } finally {
      clearTimeout(timer);
    }
  };

  return {
    async send(item, files) {
      if (item.userId !== userId) return { status: 401, body: null };
      const token = await session.accessToken(userId, item.workshopId);
      if (!token) {
        return { status: session.paused ? 503 : 401, body: null };
      }
      const first = await attempt(item, files, token);
      if (first.status !== 401) {
        return first;
      }
      const renewed = await session.refreshAfterRejection(token, userId, item.workshopId);
      if (renewed) return attempt(item, files, renewed);
      return session.paused ? { status: 503, body: null } : first;
    },
  };
}

async function readBody(response: Response): Promise<unknown> {
  try {
    return (response.headers.get('content-type') ?? '').includes('json') ? await response.json() : null;
  } catch {
    return null;
  }
}
