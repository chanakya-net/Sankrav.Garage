import { Injectable } from '@angular/core';
import type { AuthSessionResponse } from '../api/garage.contracts';
import { clearStaffBrowserMarker, markStaffBrowser } from './staff-browser-marker';
import { deleteRememberedSession, readRememberedSession, writeRememberedSession } from './remembered-session.store';
import { type StoredAuthSession, parseStoredSession, toStoredSession } from './session-record';

export type { StoredAuthSession } from './session-record';

/** Stage 1–2 kept "remember me" here; read once, moved to IndexedDB, then deleted (S3-7). */
export const LEGACY_LOCAL_SESSION_KEY = 'garage.auth.session.local';
const TEMP_SESSION_KEY = 'garage.auth.session.temporary';
const LAST_EMAIL_KEY = 'garage.auth.last-email';

/**
 * Where the session lives on the phone:
 * - "remember me": IndexedDB, so the service worker can upload photos after the app closes (Android).
 * - otherwise: sessionStorage only, gone when the tab closes; its photos upload only while the app is open.
 * If IndexedDB cannot be opened (some private modes), "remember me" falls back to localStorage.
 */
@Injectable({ providedIn: 'root' })
export class AuthStorage {
  /** Synchronous part: the tab-only session. The remembered one needs `loadRememberedSession`. */
  loadSession(): StoredAuthSession | null {
    return this.marked(this.tryRead(() => this.readWebStorage(globalThis.sessionStorage, TEMP_SESSION_KEY, false)));
  }

  async loadRememberedSession(): Promise<StoredAuthSession | null> {
    const legacy = this.tryRead(() => this.readWebStorage(globalThis.localStorage, LEGACY_LOCAL_SESSION_KEY, true));
    try {
      const stored = await readRememberedSession();
      if (stored) {
        return this.marked(stored);
      }
      if (legacy) {
        await writeRememberedSession(legacy);
        this.removeLegacy();
      }
      return this.marked(legacy);
    } catch {
      return this.marked(legacy);
    }
  }

  /** Resolves once the session is safely written, so a refresh can release its lock afterwards. */
  async saveSession(session: StoredAuthSession): Promise<void> {
    markStaffBrowser(session.rememberMe);
    this.removeWebStorage(globalThis.sessionStorage, TEMP_SESSION_KEY);
    if (!session.rememberMe) {
      this.removeLegacy();
      void deleteRememberedSession().catch(() => undefined);
      this.writeWebStorage(globalThis.sessionStorage, TEMP_SESSION_KEY, session);
      return;
    }
    try {
      await writeRememberedSession(session);
      this.removeLegacy();
    } catch {
      this.writeWebStorage(globalThis.localStorage, LEGACY_LOCAL_SESSION_KEY, session);
    }
  }

  /**
   * Shared-phone rule: Web Storage is cleared before this returns, and the IndexedDB delete is issued in
   * the same tick. Callers also broadcast SESSION_CLEARED so a running service worker stops.
   */
  clearSession(): Promise<void> {
    clearStaffBrowserMarker();
    this.removeWebStorage(globalThis.sessionStorage, TEMP_SESSION_KEY);
    this.removeLegacy();
    return deleteRememberedSession().catch(() => undefined);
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
    this.removeWebStorage(globalThis.localStorage, LAST_EMAIL_KEY);
  }

  toStoredSession(response: AuthSessionResponse, rememberMe: boolean): StoredAuthSession {
    return toStoredSession(response, rememberMe);
  }

  /** A session found on this phone keeps the staff-browser marker in place, for as long as that session lasts. */
  private marked(session: StoredAuthSession | null): StoredAuthSession | null {
    if (session) {
      markStaffBrowser(session.rememberMe);
    }
    return session;
  }

  /** No session was found at start-up: a marker left from an earlier sign-in no longer belongs to anyone. */
  forgetStaffBrowser(): void {
    clearStaffBrowserMarker();
  }

  private removeLegacy(): void {
    this.removeWebStorage(globalThis.localStorage, LEGACY_LOCAL_SESSION_KEY);
  }

  private tryRead<T>(reader: () => T): T | null {
    try {
      return reader();
    } catch {
      return null;
    }
  }

  private writeWebStorage(storage: Storage | undefined, key: string, session: StoredAuthSession): void {
    try {
      storage?.setItem(key, JSON.stringify(session));
    } catch {
      // Ignore quota or restricted storage failures.
    }
  }

  private removeWebStorage(storage: Storage | undefined, key: string): void {
    try {
      storage?.removeItem(key);
    } catch {
      // Ignore storage access errors.
    }
  }

  private readWebStorage(storage: Storage | undefined, key: string, rememberMe: boolean): StoredAuthSession | null {
    const raw = storage?.getItem(key);
    if (!raw || !storage) {
      return null;
    }
    let parsed: StoredAuthSession | null;
    try {
      parsed = parseStoredSession(JSON.parse(raw), rememberMe);
    } catch {
      parsed = null;
    }
    if (!parsed) {
      storage.removeItem(key);
    }
    return parsed;
  }
}
