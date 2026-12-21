import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';

// Only revocation capabilities survive local sign-out. Neither access nor refresh credentials may be queued.
const PREFIX = 'garage.revoke.';

@Injectable({ providedIn: 'root' })
export class SignOutQueue {
  private readonly http = inject(HttpClient);
  private readonly pending = new Map<string, string>();
  private readonly destroyRef = inject(DestroyRef);
  private timer?: ReturnType<typeof setTimeout>;
  private delay = 2_000;
  private active = false;
  readonly notice = signal(false);

  constructor() {
    try {
      for (const key of Object.keys(localStorage)) {
        const token = key.startsWith(PREFIX) && localStorage.getItem(key);
        if (token) {
          this.pending.set(key, token);
        }
      }
    } catch {
      // Restricted browser. Continue in memory.
    }
    const retry = () => void this.flush();
    globalThis.addEventListener('online', retry);
    this.destroyRef.onDestroy(() => {
      globalThis.removeEventListener('online', retry);
      clearTimeout(this.timer);
    });
    if (this.pending.size) {
      this.notice.set(true);
      queueMicrotask(retry);
    }
  }

  enqueue(token: string): void {
    this.notice.set(true);
    const key = PREFIX + crypto.randomUUID();
    this.pending.set(key, token);
    try {
      localStorage.setItem(key, token);
    } catch {
      // Memory retry remains possible while the tab is open.
    }
  }

  async flush(): Promise<void> {
    if (this.active || this.destroyRef.destroyed) {
      return;
    }
    this.active = true;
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
    this.active = false;
    if (this.pending.size && !this.destroyRef.destroyed) {
      this.timer = setTimeout(() => void this.flush(), this.delay);
      this.delay = Math.min(60_000, this.delay * 2);
    }
  }
}
