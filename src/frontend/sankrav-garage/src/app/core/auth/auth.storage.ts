import { Injectable } from '@angular/core';
import type { AuthSessionResponse } from '../api/garage.contracts';

export interface StoredAuthSession extends AuthSessionResponse {
  readonly refreshTokenExpiresAt: string;
  readonly sessionId: string | null;
  readonly rememberMe: boolean;
}

const LOCAL_SESSION_KEY = 'garage.auth.session.local';
const TEMP_SESSION_KEY = 'garage.auth.session.temporary';
const LAST_EMAIL_KEY = 'garage.auth.last-email';
const DEFAULT_REFRESH_FALLBACK_MS = 14 * 24 * 60 * 60 * 1000;

@Injectable({ providedIn: 'root' })
export class AuthStorage {
  loadSession(): StoredAuthSession | null {
    return (
      this.tryRead(() => this.readFrom(globalThis.localStorage, LOCAL_SESSION_KEY)) ??
      this.tryRead(() => this.readFrom(globalThis.sessionStorage, TEMP_SESSION_KEY))
    );
  }

  saveSession(session: StoredAuthSession): void {
    this.clearSession();
    try {
      const serialized = JSON.stringify(session);
      if (session.rememberMe) {
        globalThis.localStorage?.setItem(LOCAL_SESSION_KEY, serialized);
      } else {
        globalThis.sessionStorage?.setItem(TEMP_SESSION_KEY, serialized);
      }
    } catch {
      // Ignore quota or restricted storage failures.
    }
  }

  clearSession(): void {
    try {
      globalThis.localStorage?.removeItem(LOCAL_SESSION_KEY);
    } catch {
      // Ignore storage access errors.
    }
    try {
      globalThis.sessionStorage?.removeItem(TEMP_SESSION_KEY);
    } catch {
      // Ignore storage access errors.
    }
  }

  saveLastEmail(email: string): void {
    try {
      globalThis.localStorage?.setItem(LAST_EMAIL_KEY, email.trim());
    } catch {
      // Ignore storage access errors.
    }
  }

  getLastEmail(): string {
    return this.tryRead(() => globalThis.localStorage?.getItem(LAST_EMAIL_KEY) ?? '') ?? '';
  }

  clearLastEmail(): void {
    try {
      globalThis.localStorage?.removeItem(LAST_EMAIL_KEY);
    } catch {
      // Ignore storage access errors.
    }
  }

  toStoredSession(response: AuthSessionResponse, rememberMe: boolean): StoredAuthSession {
    const refreshExpiresAt =
      response.refreshTokenExpiresAt ??
      new Date(Date.now() + DEFAULT_REFRESH_FALLBACK_MS).toISOString();

    return {
      ...response,
      refreshTokenExpiresAt: refreshExpiresAt,
      sessionId: response.sessionId ?? null,
      rememberMe,
    };
  }

  private tryRead<T>(reader: () => T): T | null {
    try {
      return reader();
    } catch {
      return null;
    }
  }

  private readFrom(storage: Storage | undefined, key: string): StoredAuthSession | null {
    const raw = storage?.getItem(key);
    if (!raw || !storage) {
      return null;
    }

    try {
      const parsed = JSON.parse(raw) as Partial<StoredAuthSession>;
      if (!parsed.accessToken || !parsed.refreshToken || !parsed.expiresAt || !parsed.user) {
        storage.removeItem(key);
        return null;
      }

      return {
        accessToken: parsed.accessToken,
        refreshToken: parsed.refreshToken,
        expiresAt: parsed.expiresAt,
        refreshTokenExpiresAt:
          parsed.refreshTokenExpiresAt ??
          new Date(Date.now() + DEFAULT_REFRESH_FALLBACK_MS).toISOString(),
        sessionId: parsed.sessionId ?? null,
        rememberMe: parsed.rememberMe ?? key === LOCAL_SESSION_KEY,
        user: parsed.user,
        activeWorkshop: parsed.activeWorkshop ?? null,
        workshops: parsed.workshops ?? [],
      };
    } catch {
      storage.removeItem(key);
      return null;
    }
  }
}
