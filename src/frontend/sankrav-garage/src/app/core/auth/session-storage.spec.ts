import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { AuthSessionResponse } from '../api/garage.contracts';
import { AuthService } from './auth.service';
import { isSameDevice } from './session-record';
import { AuthStorage, LEGACY_LOCAL_SESSION_KEY } from './auth.storage';
import { readRememberedSession } from './remembered-session.store';

const RESPONSE: AuthSessionResponse = {
  accessToken: 'jwt-1',
  refreshToken: 'refresh-1',
  expiresAt: new Date(Date.now() + 600_000).toISOString(),
  refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
  sessionId: 's1',
  user: { id: 'u1', displayName: 'Asha', email: 'a@g.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Adviser', memberId: 'm1' },
  workshops: [],
};

describe('Session on the phone (S3-7)', () => {
  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
  });

  it('compares families even when each refresh changes the session id', () => {
    const a = TestBed.inject(AuthStorage).toStoredSession({ ...RESPONSE, familyId: 'family' }, true);
    expect(isSameDevice(a, { ...a, sessionId: 'new-session' })).toBe(true);
    expect(isSameDevice(a, { ...a, familyId: 'another-family' })).toBe(false);
  });

  it('moves a stage 2 "remember me" session from localStorage to IndexedDB once', async () => {
    const storage = TestBed.inject(AuthStorage);
    localStorage.setItem(LEGACY_LOCAL_SESSION_KEY, JSON.stringify({ ...RESPONSE, rememberMe: true }));
    expect((await storage.loadRememberedSession())?.refreshToken).toBe('refresh-1');
    expect(localStorage.getItem(LEGACY_LOCAL_SESSION_KEY)).toBeNull();
    expect((await readRememberedSession())?.accessToken).toBe('jwt-1');
  });

  it('keeps a session without "remember me" in this tab only, where the service worker cannot use it', async () => {
    const storage = TestBed.inject(AuthStorage);
    await storage.saveSession(storage.toStoredSession(RESPONSE, false));
    expect(storage.loadSession()?.rememberMe).toBe(false);
    expect(await readRememberedSession()).toBeNull();
    await storage.saveSession(storage.toStoredSession(RESPONSE, true));
    expect(storage.loadSession()).toBeNull();
    expect(await readRememberedSession()).not.toBeNull();
  });

  it('restores a remembered session on start, and ignores worker refreshes for a signed-out tab', async () => {
    const storage = TestBed.inject(AuthStorage);
    await storage.saveSession(storage.toStoredSession(RESPONSE, true));
    const auth = TestBed.inject(AuthService);
    expect(auth.session()).toBeNull();
    expect(await auth.bootstrapSession()).toBe(true);
    expect(auth.user()?.id).toBe('u1');

    const channel = new BroadcastChannel('sankrav-garage.auth.session');
    const fromWorker = { ...storage.toStoredSession(RESPONSE, true), accessToken: 'jwt-2', refreshToken: 'refresh-2' };
    channel.postMessage({ type: 'SESSION_UPDATED', session: fromWorker, source: 'worker' });
    await vi.waitFor(() => expect(auth.getAccessToken()).toBe('jwt-2'));

    auth.clearLocalState(false);
    channel.postMessage({ type: 'SESSION_UPDATED', session: fromWorker, source: 'worker' });
    await new Promise((r) => setTimeout(r, 30));
    expect(auth.session()).toBeNull();
    channel.close();
  });
});
