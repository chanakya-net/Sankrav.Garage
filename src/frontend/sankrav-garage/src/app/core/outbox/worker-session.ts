import type { AuthSessionResponse } from '../api/garage.contracts';
import { type StoredAuthSession, isExpired, isSameDevice, toStoredSession } from '../auth/session-record';
import { refreshLockName } from './outbox.model';

function sameScope(a: StoredAuthSession, b: StoredAuthSession): boolean {
  return isSameDevice(a, b) && a.activeWorkshop?.workshopId === b.activeWorkshop?.workshopId;
}

const ACCESS_SKEW_MS = 30_000;

export interface WorkerSessionDeps {
  read(): Promise<StoredAuthSession | null>;
  write(session: StoredAuthSession): Promise<void>;
  fetch: typeof fetch;
  /** navigator.locks; the same lock RefreshCoordinator takes in the page. */
  locks: Pick<LockManager, 'request'> | null;
  /** Tell open pages about the new tokens (auth BroadcastChannel). */
  announce(session: StoredAuthSession): void;
  now?: () => number;
}

/**
 * The service worker's view of the "remember me" session. It reads IndexedDB again before every request,
 * so a sign-out in the page stops the next send. It refreshes inside the page's refresh lock and never
 * signs anyone out: on a refused refresh it just stops, and the page handles the 401 when next opened.
 */
export class WorkerSession {
  private cleared = false;
  paused = false;

  constructor(private readonly deps: WorkerSessionDeps) {}

  /** The page posted SESSION_CLEARED: stop at once, even before IndexedDB finishes deleting. */
  clear(): void {
    this.cleared = true;
    this.paused = false;
  }

  get isCleared(): boolean {
    return this.cleared;
  }

  async current(): Promise<StoredAuthSession | null> {
    return this.cleared ? null : this.deps.read();
  }

  /** A usable access token for `userId`, refreshing when it has expired; null means stop. */
  async accessToken(userId: string, workshopId?: string): Promise<string | null> {
    const session = await this.current();
    if (!session || session.user.id !== userId || (workshopId && session.activeWorkshop?.workshopId !== workshopId)) {
      return null;
    }
    if (!isExpired(session.expiresAt, ACCESS_SKEW_MS, this.now())) {
      return session.accessToken;
    }
    return this.refresh(session);
  }

  /** After a 401: refresh once, unless someone else already did. */
  async refreshAfterRejection(rejectedToken: string, userId: string, workshopId?: string): Promise<string | null> {
    const session = await this.current();
    if (!session || session.user.id !== userId || (workshopId && session.activeWorkshop?.workshopId !== workshopId)) {
      return null;
    }
    if (session.accessToken !== rejectedToken && !isExpired(session.expiresAt, ACCESS_SKEW_MS, this.now())) {
      return session.accessToken;
    }
    return this.refresh(session);
  }

  private refresh(presented: StoredAuthSession): Promise<string | null> {
    const run = () => this.rotate(presented);
    return this.deps.locks ? this.deps.locks.request(refreshLockName(presented.user.id), { mode: 'exclusive' }, run) : run();
  }

  private async rotate(presented: StoredAuthSession): Promise<string | null> {
    // Inside the lock: the page may have refreshed while we waited.
    const latest = await this.current();
    if (!latest || !sameScope(latest, presented)) {
      return null;
    }
    if (latest.refreshToken !== presented.refreshToken && !isExpired(latest.expiresAt, ACCESS_SKEW_MS, this.now())) {
      return latest.accessToken;
    }
    if (isExpired(latest.refreshTokenExpiresAt, 0, this.now())) {
      return null;
    }
    let response: Response;
    try {
      response = await this.deps.fetch('/api/auth/refresh', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'ngsw-bypass': 'true' },
        body: JSON.stringify({ refreshToken: latest.refreshToken }),
        cache: 'no-store',
        credentials: 'same-origin',
      });
    } catch {
      this.paused = !this.cleared;
      return null;
    }
    this.paused = !this.cleared && (response.status >= 500 || response.status === 429);
    if (!response.ok) {
      return null;
    }
    const next = toStoredSession((await response.json()) as AuthSessionResponse, true);
    // Signed out while the refresh was on its way, possibly with someone else signed in since: never
    // bring the session back, and never overwrite another person's session with these tokens.
    const after = await this.deps.read();
    if (this.cleared || !after || !sameScope(after, latest)) {
      return null;
    }
    await this.deps.write(next);
    this.deps.announce(next);
    return sameScope(next, latest) ? next.accessToken : null;
  }

  private now(): number {
    return (this.deps.now ?? Date.now)();
  }
}
