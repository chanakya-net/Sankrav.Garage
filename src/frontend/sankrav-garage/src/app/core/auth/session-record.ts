import type { AuthSessionResponse } from '../api/garage.contracts';

/** The session as kept on the phone. Shared by the page and the service worker, so no Angular here. */
export interface StoredAuthSession extends AuthSessionResponse {
  readonly refreshTokenExpiresAt: string;
  readonly sessionId: string | null;
  readonly rememberMe: boolean;
}

const DEFAULT_REFRESH_FALLBACK_MS = 14 * 24 * 60 * 60 * 1000;

export function toStoredSession(response: AuthSessionResponse, rememberMe: boolean): StoredAuthSession {
  return {
    ...response,
    refreshTokenExpiresAt:
      response.refreshTokenExpiresAt ?? new Date(Date.now() + DEFAULT_REFRESH_FALLBACK_MS).toISOString(),
    sessionId: response.sessionId ?? null,
    rememberMe,
  };
}

/** Accepts only a complete session; anything else (old format, tampering, a half write) is null. */
export function parseStoredSession(value: unknown, rememberMeDefault: boolean): StoredAuthSession | null {
  if (!value || typeof value !== 'object') {
    return null;
  }
  const parsed = value as Partial<StoredAuthSession>;
  if (!parsed.accessToken || !parsed.refreshToken || !parsed.expiresAt || !parsed.user) {
    return null;
  }
  return {
    accessToken: parsed.accessToken,
    refreshToken: parsed.refreshToken,
    expiresAt: parsed.expiresAt,
    refreshTokenExpiresAt:
      parsed.refreshTokenExpiresAt ?? new Date(Date.now() + DEFAULT_REFRESH_FALLBACK_MS).toISOString(),
    sessionId: parsed.sessionId ?? null,
    rememberMe: parsed.rememberMe ?? rememberMeDefault,
    user: parsed.user,
    activeWorkshop: parsed.activeWorkshop ?? null,
    workshops: parsed.workshops ?? [],
  };
}

export function isExpired(timestamp: string, bufferMs = 0, now = Date.now()): boolean {
  const value = Date.parse(timestamp);
  return Number.isNaN(value) || value - bufferMs <= now;
}

/** Same person on the same sign-in (a refresh keeps the session id). */
export function isSameDevice(a: StoredAuthSession, b: StoredAuthSession): boolean {
  return a.user.id === b.user.id && (a.sessionId === null || b.sessionId === null || a.sessionId === b.sessionId);
}
