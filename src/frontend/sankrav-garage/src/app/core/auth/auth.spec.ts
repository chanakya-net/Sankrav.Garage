import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { AuthSessionResponse } from '../api/garage.contracts';
import { NGSW_BYPASS_HEADER, isApiUrl } from '../service-worker/service-worker-bypass';
import { authGuard, guestGuard, ownerGuard, workshopRequiredGuard } from './auth.guards';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';
import { AuthStorage } from './auth.storage';
import { REFRESH_LOCK_MANAGER } from './refresh-coordinator.service';

function makeSession(overrides: Partial<AuthSessionResponse> = {}): AuthSessionResponse {
  return {
    accessToken: 'jwt-access-1',
    refreshToken: 'refresh-1',
    expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
    refreshTokenExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
    sessionId: 'sess-1',
    user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
    activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
    workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' }],
    ...overrides,
  };
}

function setupAuthTesting(useWebLocks = false): {
  auth: AuthService;
  storage: AuthStorage;
  http: HttpTestingController;
  httpClient: HttpClient;
  router: Router;
} {
  localStorage.clear();
  sessionStorage.clear();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      provideHttpClient(withInterceptors([authInterceptor])),
      provideHttpClientTesting(),
      {
        provide: REFRESH_LOCK_MANAGER,
        useValue: useWebLocks
          ? { request: async <T>(_n: string, _o: { mode: 'exclusive' }, cb: () => Promise<T>) => cb() }
          : null,
      },
    ],
  });
  return {
    auth: TestBed.inject(AuthService),
    storage: TestBed.inject(AuthStorage),
    http: TestBed.inject(HttpTestingController),
    httpClient: TestBed.inject(HttpClient),
    router: TestBed.inject(Router),
  };
}

describe('AuthService lifecycle & persistence', () => {
  it('classifies API URLs accurately and rejects cross-origin URLs', () => {
    expect(isApiUrl('/api/auth/sign-in')).toBe(true);
    expect(isApiUrl('/api')).toBe(true);
    expect(isApiUrl(`${globalThis.location.origin}/api/workshops`)).toBe(true);
    expect(isApiUrl('https://evil.example/api/workshops')).toBe(false);
    expect(isApiUrl('assets/i18n/en-IN.json')).toBe(false);
  });

  it('persists sessions across reloads, refreshes expired access tokens, and clears on sign-out', async () => {
    const { auth, storage, http, router } = setupAuthTesting(true);
    const sample = makeSession();

    const signInPromise = auth.signIn('asha@garage.in', 'Password123!', undefined, true);
    (await vi.waitFor(() => http.expectOne('/api/auth/sign-in'))).flush(sample);
    await signInPromise;
    expect(auth.isAuthenticated()).toBe(true);
    expect(auth.getLastRememberedEmail()).toBe('asha@garage.in');
    // "Remember me" lives in IndexedDB (S3-7), not in Web Storage.
    expect((await storage.loadRememberedSession())?.refreshToken).toBe('refresh-1');
    expect(storage.loadSession()).toBeNull();
    expect(localStorage.getItem('garage.auth.session.local')).toBeNull();

    // Simulate expired access token with valid refresh token -> bootstrapSession refreshes silently
    auth.applySession(makeSession({ expiresAt: new Date(Date.now() - 5_000).toISOString() }), true);
    expect(auth.isAuthenticated()).toBe(false);
    const bootPromise = auth.bootstrapSession();
    await new Promise((r) => setTimeout(r, 0));
    const refReq = (await vi.waitFor(() => http.expectOne('/api/auth/refresh')));
    expect(refReq.request.headers.get(NGSW_BYPASS_HEADER)).toBe('true');
    refReq.flush(makeSession({ accessToken: 'jwt-access-2', refreshToken: 'refresh-2' }));
    expect(await bootPromise).toBe(true);
    expect(auth.getAccessToken()).toBe('jwt-access-2');

    // Shared-phone sign-out clears memory, localStorage, sessionStorage, and last email immediately
    sessionStorage.setItem('temp-draft', 'secret');
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const signOutPromise = auth.signOut();
    expect(auth.isAuthenticated()).toBe(false);
    expect(storage.loadSession()).toBeNull();
    expect(auth.getLastRememberedEmail()).toBe('');
    expect(sessionStorage.getItem('temp-draft')).toBeNull();
    await vi.waitFor(async () => expect(await storage.loadRememberedSession()).toBeNull());
    (await vi.waitFor(() => http.expectOne('/api/auth/sign-out'))).flush(null);
    await signOutPromise;
    expect(navSpy).toHaveBeenCalledWith('/sign-in', { replaceUrl: true });
    http.verify();
  });

  it('handles temporary sessionStorage mode, register, verify, password reset, and accept invitation', async () => {
    const { auth, storage, http } = setupAuthTesting(false);
    const sample = makeSession();
    const regP = auth.register({ displayName: 'Asha', email: 'asha@garage.in' });
    (await vi.waitFor(() => http.expectOne('/api/auth/register'))).flush({ message: 'sent' });
    expect((await regP).message).toBe('sent');
    const resendP = auth.resendVerification('asha@garage.in');
    (await vi.waitFor(() => http.expectOne('/api/auth/resend-verification'))).flush({ message: 'resent' });
    expect((await resendP).message).toBe('resent');
    const verifyP = auth.verifyEmail('asha@garage.in', '123456', 'Password123!');
    (await vi.waitFor(() => http.expectOne('/api/auth/verify-email'))).flush(sample);
    await verifyP;
    const signInTemp = auth.signIn('asha@garage.in', 'Password123!', undefined, false);
    (await vi.waitFor(() => http.expectOne('/api/auth/sign-in'))).flush(sample);
    await signInTemp;
    expect(storage.loadSession()?.rememberMe).toBe(false);
    expect(auth.getLastRememberedEmail()).toBe('');
    const resetReq = auth.requestPasswordReset('asha@garage.in');
    (await vi.waitFor(() => http.expectOne('/api/auth/password-reset'))).flush({ message: 'ok' });
    await resetReq;
    const resetConf = auth.confirmPasswordReset('asha@garage.in', '123456', 'NewPass123!');
    (await vi.waitFor(() => http.expectOne('/api/auth/password-reset/confirm'))).flush(null);
    await resetConf;
    const accept = auth.acceptInvitation({ token: 'inv-tok', displayName: 'Ravi', password: 'Password123!' });
    (await vi.waitFor(() => http.expectOne('/api/invitations/accept'))).flush(sample);
    await accept;
    http.verify();
  });
});

describe('authInterceptor and route guards', () => {
  it('refreshes and retries once on 401, and redirects when refresh fails', async () => {
    const { auth, http, httpClient, router } = setupAuthTesting(false);
    auth.applySession(makeSession());
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    // 401 triggers refresh + transparent retry
    const okPromise = firstValueFrom(httpClient.get<{ ok: boolean }>('/api/workshops/w1/members'));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await new Promise((r) => setTimeout(r, 0));
    const refresh = await vi.waitFor(() => http.expectOne('/api/auth/refresh'));
    refresh.flush(makeSession({ accessToken: 'jwt-refreshed', refreshToken: 'refresh-2' }));
    await new Promise((r) => setTimeout(r, 0));
    const retryReq = (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members')));
    expect(retryReq.request.headers.get('Authorization')).toBe('Bearer jwt-refreshed');
    retryReq.flush({ ok: true });
    expect((await okPromise).ok).toBe(true);

    // Signed-in user calling /api/invitations/accept with expired token refreshes and retries
    const invP = firstValueFrom(httpClient.post<{ ok: boolean }>('/api/invitations/accept', { token: 't1' }));
    (await vi.waitFor(() => http.expectOne('/api/invitations/accept'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await new Promise((r) => setTimeout(r, 0));
    const inviteRefresh = await vi.waitFor(() => http.expectOne('/api/auth/refresh'));
    inviteRefresh.flush(makeSession({ accessToken: 'jwt-inv-fresh', refreshToken: 'refresh-3' }));
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/invitations/accept'))).flush({ ok: true });
    expect((await invP).ok).toBe(true);
    // Transient network error (status 0) during 401 refresh preserves session
    const blipP = firstValueFrom(httpClient.get('/api/workshops/w1/members')).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/auth/refresh'))).error(new ProgressEvent('error'));
    await blipP;
    expect(auth.session()).not.toBeNull();
    expect(navSpy).not.toHaveBeenCalled();

    // Second 401 where refresh fails with 401 clears session and navigates to /sign-in
    const failPromise = firstValueFrom(httpClient.get('/api/workshops/w1/members')).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/auth/refresh'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await failPromise;
    expect(auth.isAuthenticated()).toBe(false);
    expect(navSpy).toHaveBeenCalledWith('/sign-in', { replaceUrl: true });

    // Non-API asset skips bypass header
    const assetP = firstValueFrom(httpClient.get('assets/i18n/en-IN.json'));
    const assetReq = (await vi.waitFor(() => http.expectOne('assets/i18n/en-IN.json')));
    expect(assetReq.request.headers.has(NGSW_BYPASS_HEADER)).toBe(false);
    assetReq.flush({});
    await assetP;
    http.verify();
  });

  it('enforces auth, workshopRequired, owner, and guest route guards', async () => {
    const { auth } = setupAuthTesting();
    const run = <T>(fn: () => Promise<T>): Promise<T> => TestBed.runInInjectionContext(fn);

    expect(await run(() => authGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);
    expect(await run(() => workshopRequiredGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);
    expect(await run(() => ownerGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);
    expect(await run(() => guestGuard({} as never, {} as never) as Promise<unknown>)).toBe(true);

    auth.applySession(makeSession({ activeWorkshop: null, workshops: [] }));
    expect(await run(() => authGuard({} as never, {} as never) as Promise<unknown>)).toBe(true);
    expect(await run(() => workshopRequiredGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);
    expect(await run(() => guestGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);

    auth.applySession(
      makeSession({
        activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Mechanic', memberId: 'm2' },
      }),
    );
    expect(await run(() => workshopRequiredGuard({} as never, {} as never) as Promise<unknown>)).toBe(true);
    expect(await run(() => ownerGuard({} as never, {} as never) as Promise<unknown>)).not.toBe(true);

    auth.applySession(makeSession());
    expect(await run(() => ownerGuard({} as never, {} as never) as Promise<unknown>)).toBe(true);
  });
});

describe('AuthStorage & successor adoption', () => {
  it('cleans invalid stored JSON, adopts successor session from storage, and handles expired refresh tokens', async () => {
    const { auth, storage, http, httpClient, router } = setupAuthTesting(false);
    localStorage.setItem('garage.auth.session.local', '{not-json');
    expect(storage.loadSession()).toBeNull();
    localStorage.setItem('garage.auth.session.local', JSON.stringify({ accessToken: 'only' }));
    expect(storage.loadSession()).toBeNull();

    // Expired access + expired refresh clears session during bootstrap
    auth.applySession(
      makeSession({
        expiresAt: new Date(Date.now() - 10_000).toISOString(),
        refreshTokenExpiresAt: new Date(Date.now() - 1_000).toISOString(),
      }),
    );
    expect(await auth.bootstrapSession()).toBe(false);
    expect(auth.session()).toBeNull();

    // Adopt successor session rotated by another tab without hitting /api/auth/refresh
    auth.applySession(makeSession({ refreshToken: 'refresh-old' }));
    const successor = storage.toStoredSession(makeSession({ accessToken: 'jwt-tab2', refreshToken: 'refresh-tab2' }), true);
    storage.saveSession(successor);
    const adopted = await auth.refresh();
    expect(adopted?.accessToken).toBe('jwt-tab2');

    // 401 with no refresh token clears state and redirects immediately
    auth.clearLocalState();
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const errP = firstValueFrom(httpClient.get('/api/workshops/w1/members')).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await errP;
    expect(navSpy).toHaveBeenCalledWith('/sign-in', { replaceUrl: true });
    http.verify();
  });

  it('signs out when a refreshed retry still returns 401 and keeps unauthenticated invitation accept on page', async () => {
    const { auth, http, httpClient, router } = setupAuthTesting(false);
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    // Unauthenticated /api/invitations/accept 401 does NOT force redirect away from accept page
    const unauthInv = firstValueFrom(httpClient.post('/api/invitations/accept', { token: 't1' })).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/invitations/accept'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await unauthInv;
    expect(navSpy).not.toHaveBeenCalled();

    // Retry returning 401 after refresh signs out and redirects to /sign-in
    auth.applySession(makeSession());
    const failRetry = firstValueFrom(httpClient.get('/api/workshops/w1/members')).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/auth/refresh'))).flush(makeSession({ accessToken: 'jwt-2', refreshToken: 'ref-2' }));
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush({}, { status: 401, statusText: 'Unauthorized' });
    await failRetry;
    expect(auth.session()).toBeNull();
    expect(navSpy).toHaveBeenCalledWith('/sign-in', { replaceUrl: true });
    http.verify();
  });
});
