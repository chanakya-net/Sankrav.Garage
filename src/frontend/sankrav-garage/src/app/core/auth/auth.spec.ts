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
import { SignOutQueue } from './sign-out-queue';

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
    expect(isApiUrl('/api/identity/start')).toBe(true);
    expect(isApiUrl('/api')).toBe(true);
    expect(isApiUrl(`${globalThis.location.origin}/api/workshops`)).toBe(true);
    expect(isApiUrl('https://evil.example/api/workshops')).toBe(false);
    expect(isApiUrl('assets/i18n/en-IN.json')).toBe(false);
  });

  it('persists sessions across reloads, refreshes expired access tokens, and clears on sign-out', async () => {
    const { auth, storage, http, router } = setupAuthTesting(true);
    const sample = makeSession();

    await auth.acceptSession(sample, true);
    expect(auth.isAuthenticated()).toBe(true);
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

    // Sign-out clears memory, localStorage, sessionStorage, and last email immediately
    sessionStorage.setItem('temp-draft', 'secret');
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const signOutPromise = auth.signOut();
    expect(auth.isAuthenticated()).toBe(false);
    expect(storage.loadSession()).toBeNull();
    expect(localStorage.getItem('garage.auth.last-email')).toBeNull();
    expect(sessionStorage.getItem('temp-draft')).toBeNull();
    await vi.waitFor(async () => expect(await storage.loadRememberedSession()).toBeNull());
    (await vi.waitFor(() => http.expectOne('/api/auth/sign-out'))).flush(null);
    await signOutPromise;
    expect(navSpy).toHaveBeenCalledWith('/sign-in', { replaceUrl: true });
    http.verify();
  });

  it('preserves an unconsumed refresh token and drafts through a provider outage', async () => {
    const { auth, storage, http } = setupAuthTesting();
    await auth.acceptSession(makeSession(), false);
    sessionStorage.setItem('draft', 'shift');
    const pending = auth.refresh();
    const req = await vi.waitFor(() => http.expectOne('/api/auth/refresh'));
    req.flush({}, { status: 503, statusText: 'Unavailable', headers: { 'Retry-After': '10' } });
    expect(await pending).toBeNull();
    expect(auth.paused()).toBe(true);
    expect(storage.loadSession()?.refreshToken).toBe('refresh-1');
    expect(sessionStorage.getItem('draft')).toBe('shift');
  });

  it('queues only a revocation token when offline and retries upon reconnect', async () => {
    const { auth, http, router } = setupAuthTesting();
    vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    await auth.acceptSession(makeSession({ signOutToken: 'revoke-only' }), false);
    const pending = auth.signOut();
    const req = await vi.waitFor(() => http.expectOne('/api/auth/sign-out'));
    expect(req.request.body).toEqual({ signOutToken: 'revoke-only' });
    req.error(new ProgressEvent('error'));
    await pending;
    expect(auth.session()).toBeNull();
    expect(Object.values(localStorage).sort()).toEqual(['1', 'revoke-only']);
    window.dispatchEvent(new Event('online'));
    http.expectOne('/api/auth/sign-out').flush({ centralSignOut: 'pending' });
    await vi.waitFor(() => expect(Object.keys(localStorage)).toEqual(['garage.freshLogin']));
    expect(await TestBed.inject(SignOutQueue).beforeLogin()).toBe(true);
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

  it('signs out when a refreshed retry still returns 401 and keeps unauthenticated completion on page', async () => {
    const { auth, http, httpClient, router } = setupAuthTesting(false);
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    // Unauthenticated /api/identity/complete 401 does NOT force redirect away from accept page
    const unauthInv = firstValueFrom(httpClient.post('/api/identity/complete', { token: 't1' })).catch((e: unknown) => e);
    (await vi.waitFor(() => http.expectOne('/api/identity/complete'))).flush({}, { status: 401, statusText: 'Unauthorized' });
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
