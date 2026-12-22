import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { captureEntry, takeEntry } from '../../core/auth/identity-entry';
import { IdentityNavigation, safeNavigation } from './identity-navigation';

const portal = 'https://account.example';
const bootstrap = { accountPortal: portal, csrf: 'anti-forgery' };
const navigationUrl = portal + '/authorize';
const root = '/api/identity/';

function setup() {
  sessionStorage.clear();
  localStorage.clear();
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { identity: TestBed.inject(IdentityNavigation), http: TestBed.inject(HttpTestingController) };
}

describe('Identity navigation', () => {
  it('accepts only HTTPS links on the exact portal origin', () => {
    expect(safeNavigation(navigationUrl, portal)).toBe(navigationUrl);
    for (const invalid of ['http://account.example', portal + '.evil', portal + ':999', 'https://user@account.example']) {
      expect(() => safeNavigation(invalid, portal)).toThrow();
    }
  });

  it('consumes a handoff before routing and never reads it a second time', () => {
    history.replaceState(null, '', '/join#a_b-c');
    captureEntry();
    expect(location.hash).toBe('');
    expect(takeEntry()).toBe('a_b-c');
    expect(takeEntry()).toBeNull();
    history.replaceState(null, '', '/');
  });

  it('rejects malformed invitation and app inputs before bootstrap', async () => {
    const { identity, http } = setup();
    await expect(identity.start({ mode: 'join', entry: 'a'.repeat(1025) })).rejects.toThrow();
    await expect(identity.start({ mode: 'join', entry: '/bad' })).rejects.toThrow();
    await expect(identity.start({ mode: 'app', entry: 'short' })).rejects.toThrow();
    http.verify();
  });

  it('drains a pending sign-out before beginning a fresh login', async () => {
    const { identity, http } = setup();
    localStorage.setItem('garage.revoke.test', 'revoker');
    const pending = identity.start({ mode: 'web' });
    http.expectNone(root + 'bootstrap');
    http.expectOne('/api/auth/sign-out').flush({ centralSignOut: 'pending' });
    (await vi.waitFor(() => http.expectOne(root + 'bootstrap'))).flush(bootstrap);
    const request = await vi.waitFor(() => http.expectOne(root + 'start'));
    expect(request.request.body).toMatchObject({ forceFresh: true });
    request.flush({ navigationUrl });
    await pending;
    http.verify();
  });

  it('passes the fresh-login and second-factor demands of the app to Account', async () => {
    const { identity, http } = setup();
    const pending = identity.start({ mode: 'app', entry: 'a'.repeat(43) });
    (await vi.waitFor(() => http.expectOne(root + 'bootstrap'))).flush(bootstrap);
    (await vi.waitFor(() => http.expectOne(root + 'app/bind'))).flush({ forceFresh: true, requireMfa: true });
    const request = await vi.waitFor(() => http.expectOne(root + 'start'));
    expect(request.request.body).toMatchObject({ forceFresh: true, requireMfa: true });
    request.flush({ navigationUrl });
    await pending;
    http.verify();
  });

  it('binds an app start and returns a link without installing a session in the browser', async () => {
    const { identity, http } = setup();
    const attempt = 'a'.repeat(43);
    const pending = identity.start({ mode: 'app', entry: attempt });
    (await vi.waitFor(() => http.expectOne(root + 'bootstrap'))).flush(bootstrap);
    const bind = await vi.waitFor(() => http.expectOne(root + 'app/bind'));
    expect(bind.request.body).toEqual({ attempt });
    expect(bind.request.headers.get('X-CSRF')).toBe(bootstrap.csrf);
    bind.flush({ forceFresh: false });
    const start = await vi.waitFor(() => http.expectOne(root + 'start'));
    expect(start.request.body).toEqual({
      tabDigest: expect.stringMatching(/^[a-zA-Z0-9_-]{43}$/), returnPage: '/app-return', forceFresh: false,
    });
    start.flush({ navigationUrl });
    expect(await pending).toBe(navigationUrl);
    const complete = identity.complete();
    expect(sessionStorage.length).toBe(0);
    (await vi.waitFor(() => http.expectOne(root + 'bootstrap'))).flush(bootstrap);
    const request = await vi.waitFor(() => http.expectOne(root + 'complete'));
    expect(request.request.body.tabSecret).toHaveLength(43);
    request.flush({ outcome: 'app-return', returnUrl: 'https://garage.example/app-return/android#' + attempt });
    expect((await complete).result.outcome).toBe('app-return');
    expect((await identity.complete()).result.outcome).toBe('wrong-tab');
    http.verify();
  });
});
