import { Injectable, InjectionToken, inject } from '@angular/core';

export interface RefreshLockManager {
  request<T>(
    name: string,
    options: { readonly mode: 'exclusive' },
    callback: () => Promise<T>,
  ): Promise<T>;
}

export const REFRESH_LOCK_MANAGER = new InjectionToken<RefreshLockManager | null>('REFRESH_LOCK_MANAGER', {
  providedIn: 'root',
  factory: () => (typeof navigator !== 'undefined' && navigator.locks ? navigator.locks : null),
});

const LOCK_PREFIX = 'garage.auth.refresh';
const LEASE_PREFIX = 'garage.auth.refresh-lease';
const LEASE_TTL_MS = 15_000;
const LEASE_WAIT_LIMIT_MS = 10_000;
const LEASE_POLL_MS = 100;

interface Lease {
  readonly owner: string;
  readonly expiresAt: number;
}

/**
 * Serializes refresh token rotation across browser tabs for a given user so two tabs never
 * present the same single-use refresh token concurrently.
 */
@Injectable({ providedIn: 'root' })
export class RefreshCoordinator {
  private readonly locks = inject(REFRESH_LOCK_MANAGER);
  private readonly owner = createOwnerId();

  async runExclusive<T>(userId: string, work: () => Promise<T>): Promise<T> {
    const lockName = `${LOCK_PREFIX}:${userId}`;
    if (this.locks) {
      return this.locks.request(lockName, { mode: 'exclusive' }, work);
    }

    const leaseKey = `${LEASE_PREFIX}:${userId}`;
    const release = await this.acquireLease(leaseKey);
    try {
      return await work();
    } finally {
      release();
    }
  }

  private async acquireLease(key: string): Promise<() => void> {
    const deadline = Date.now() + LEASE_WAIT_LIMIT_MS;
    while (Date.now() < deadline) {
      const release = this.tryTakeLease(key);
      if (release) {
        return release;
      }
      await new Promise((resolve) => setTimeout(resolve, LEASE_POLL_MS));
    }
    return noop;
  }

  private tryTakeLease(key: string): (() => void) | null {
    const storage = getLocalStorage();
    if (!storage) {
      return noop;
    }

    try {
      const now = Date.now();
      const existing = parseLease(storage.getItem(key));
      if (existing && existing.owner !== this.owner && existing.expiresAt > now) {
        return null;
      }

      const lease: Lease = { owner: this.owner, expiresAt: now + LEASE_TTL_MS };
      storage.setItem(key, JSON.stringify(lease));
      if (parseLease(storage.getItem(key))?.owner !== this.owner) {
        return null;
      }

      return () => {
        try {
          if (parseLease(storage.getItem(key))?.owner === this.owner) {
            storage.removeItem(key);
          }
        } catch {
          // Storage unavailable; lease expires naturally.
        }
      };
    } catch {
      return noop;
    }
  }
}

function getLocalStorage(): Storage | null {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage;
  } catch {
    return null;
  }
}

function noop(): void {
  // No release required.
}

function parseLease(raw: string | null): Lease | null {
  if (!raw) {
    return null;
  }
  try {
    const parsed = JSON.parse(raw) as Partial<Lease>;
    return typeof parsed.owner === 'string' && typeof parsed.expiresAt === 'number'
      ? { owner: parsed.owner, expiresAt: parsed.expiresAt }
      : null;
  } catch {
    return null;
  }
}

function createOwnerId(): string {
  return typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID()
    : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}
