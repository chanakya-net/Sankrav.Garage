import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

// Only revocation capabilities survive local sign-out. Neither access nor refresh credentials may be queued.
const FRESH = 'garage.freshLogin';
const PREFIX = 'garage.revoke.';

@Injectable({ providedIn: 'root' })
export class SignOutQueue {
  private readonly http = inject(HttpClient);
  private readonly pending = new Map<string, string>();
  private readonly destroyRef = inject(DestroyRef);
  private timer?: ReturnType<typeof setTimeout>;
  private delay = 2_000;
  private active: Promise<void> | null = null;
  /** Somebody signed out here and nobody has signed in since, so the next sign-in must ask again. */
  private signedOut = false;

  private load(): void {
    try {
      if (localStorage.getItem(FRESH)) this.signedOut = true;
      for (const key of Object.keys(localStorage)) {
        const token = key.startsWith(PREFIX) && localStorage.getItem(key);
        if (token) {
          this.pending.set(key, token);
        }
      }
    } catch {
      // Restricted browser. Continue in memory.
    }
  }

  constructor() {
    this.load();
    const retry = () => void this.flush();
    globalThis.addEventListener('online', retry);
    this.destroyRef.onDestroy(() => {
      globalThis.removeEventListener('online', retry);
      clearTimeout(this.timer);
    });
    if (this.pending.size) {
      this.signedOut = true;
      queueMicrotask(retry);
    }
  }

  enqueue(token: string): void {
    this.signedOut = true;
    const key = PREFIX + crypto.randomUUID();
    this.pending.set(key, token);
    try {
      localStorage.setItem(key, token);
      localStorage.setItem(FRESH, '1');
    } catch {
      // Memory retry remains possible while the tab is open.
    }
  }

  async beforeLogin(): Promise<boolean> {
    this.load();
    const fresh = this.pending.size > 0 || this.signedOut;
    if (this.pending.size) await this.flush();
    return fresh;
  }

  signedIn(): void {
    if (this.pending.size) return;
    this.signedOut = false;
    try {
      localStorage.removeItem(FRESH);
    } catch {
      // Continue with the in-memory flag.
    }
  }

  flush(): Promise<void> {
    if (this.destroyRef.destroyed) return Promise.resolve();
    this.active ??= this.send().finally(() => {
      this.active = null;
    });
    return this.active;
  }

  private async send(): Promise<void> {
    clearTimeout(this.timer);
    for (const [key, signOutToken] of this.pending) {
      try {
        await firstValueFrom(this.http.post('/api/auth/sign-out', { signOutToken }, { timeout: 12_000, redirect: 'error' }));
      } catch (error) {
        if (!(error instanceof HttpErrorResponse && [400, 401, 410].includes(error.status))) {
          continue;
        }
      }
      this.pending.delete(key);
      try {
        localStorage.removeItem(key);
      } catch {
        // Repeating the revocation is safe.
      }
    }
    if (this.pending.size && !this.destroyRef.destroyed) {
      this.timer = setTimeout(() => void this.flush(), this.delay);
      this.delay = Math.min(60_000, this.delay * 2);
    }
  }
}
