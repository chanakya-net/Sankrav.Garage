import { type Page, expect, test } from '@playwright/test';
import { createHash } from 'node:crypto';

const workshop = { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' };
const session = {
  accessToken: 'jwt-owner', refreshToken: 'ref-owner', signOutToken: 'revoke-only', sessionId: 's1',
  expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
  user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
  activeWorkshop: workshop, workshops: [workshop],
};

const portal = 'https://account.example';
const button = 'Continue with Sankrav Account';

// Redirect through a second origin. The API fixture checks the real browser's tab binding.
async function identity(page: Page, complete: () => object, start?: (body: Record<string, unknown>) => void) {
  const base = 'http://127.0.0.1:4300';
  let digest = '';
  await page.route(portal + '/authorize', (route) => route.fulfill({
    status: 303, headers: { location: base + '/sign-in?complete=1' },
  }));
  await page.route('**/api/identity/**', (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    expect(request.headers()['ngsw-bypass']).toBe('true');
    expect(request.headers()['authorization']).toBeUndefined();
    if (path.endsWith('/bootstrap')) {
      return route.fulfill({ json: { csrf: 'xsrf', accountPortal: portal } });
    }
    expect(request.headers()['x-csrf']).toBe('xsrf');
    const body = request.postDataJSON();
    if (path.endsWith('/complete')) {
      expect(createHash('sha256').update(body.tabSecret).digest('base64url')).toBe(digest);
      return route.fulfill({ json: complete() });
    }
    if (path.endsWith('/app/bind')) return route.fulfill({ json: { forceFresh: true } });
    start?.(body);
    digest = body.tabDigest;
    return route.fulfill({ json: { navigationUrl: portal + '/authorize' } });
  });
  await page.route('**/api/jobs?**', (route) => route.fulfill({ json: { jobs: [], ageingAfterDays: 7, timeZone: 'Asia/Kolkata' } }));
  await page.route('**/api/alerts*', (route) => route.fulfill({ json: [] }));
}

async function signIn(page: Page) {
  await page.goto('/sign-in');
  await expect(page.locator('input:not([type=checkbox])')).toHaveCount(0);
  await page.getByRole('button', { name: button }).click();
}

test('first use creates a workshop, a second factor refusal forces a fresh start', async ({ page }) => {
  let forceFresh = false;
  await identity(page, () => ({ outcome: 'signed-in', session: { ...session, activeWorkshop: null, workshops: [] } }),
    (body) => { forceFresh = body.forceFresh === true; });
  await page.route('**/api/workshops', (route) => forceFresh
    ? route.fulfill({ status: 201, json: { workshop: { id: 'w1' }, session } })
    : route.fulfill({ status: 403, json: { code: 'second-factor-needed' } }));
  await signIn(page);
  for (let attempt = 0; attempt < 2; attempt++) {
    await expect(page).toHaveURL(/\/workshop-setup$/);
    const name = page.locator('input[formcontrolname="name"]');
    const phone = page.locator('input[formcontrolname="phone"]');
    const address = page.locator('textarea[formcontrolname="address"]');
    if (attempt === 0) {
      await name.fill('Apex Motors');
      await phone.fill('+919876543210');
      await address.fill('42 Ring Road');
    } else {
      await expect(name).toHaveValue('Apex Motors');
      await expect(phone).toHaveValue('+919876543210');
      await expect(address).toHaveValue('42 Ring Road');
    }
    await page.getByRole('button', { name: 'Create workshop' }).click();
    if (attempt === 0) {
      await expect(page.getByRole('heading', { name: 'Two-step verification needed' })).toBeVisible();
      await expect(page.getByRole('link', { name: 'Manage Sankrav Account' })).toHaveAttribute('href', portal + '/Account/Security');
      await page.getByRole('button', { name: 'Continue', exact: true }).click();
    }
  }
  await expect(page).toHaveURL(/\/app\/jobs$/);
  await expect(page.getByText('No open jobs yet')).toBeVisible();
  expect(await page.evaluate(() => sessionStorage.getItem('garage.workshop-setup-draft'))).toBeNull();
});

test('shared phone forces fresh sign-in, clears before logout and retries offline with only a revocation token', async ({ page }) => {
  let first = true;
  await identity(page, () => ({ outcome: 'signed-in', session: first ? session : {
    ...session, user: { ...session.user, id: 'u2', displayName: 'Ravi' }, activeWorkshop: { ...workshop, role: 'Mechanic' },
  } }), (body) => expect(body).toMatchObject({ sharedDevice: true, forceFresh: true }));
  await page.goto('/sign-in');
  await page.getByLabel('Shared phone').check();
  await expect(page.getByLabel('Keep me signed in on this device')).toHaveCount(0);
  await page.getByRole('button', { name: button }).click();
  await expect(page.getByText('Asha', { exact: false })).toBeVisible();
  let calls = 0;
  await page.route('**/api/auth/sign-out', async (route) => {
    expect(route.request().postDataJSON()).toEqual({ signOutToken: 'revoke-only' });
    expect(await page.evaluate(() => sessionStorage.length)).toBe(0);
    if (++calls === 1) return route.abort('internetdisconnected');
    return route.fulfill({ json: { centralSignOut: 'pending' } });
  });
  await page.getByTestId('sign-out-button').click();
  await expect(page.getByText(/Signing out of your Sankrav Account/)).toBeVisible();
  await expect.poll(() => calls).toBe(1);
  await page.evaluate(() => dispatchEvent(new Event('online')));
  await expect.poll(() => calls).toBe(2);
  first = false;
  await page.getByRole('button', { name: button }).click();
  await expect(page.getByText('Ravi', { exact: false })).toBeVisible();
  await expect(page.getByText('Asha', { exact: false })).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Staff' })).toHaveCount(0);
  await page.reload();
  await expect(page.getByText('Ravi', { exact: false })).toBeVisible();
});

test('multiple memberships open a workshop chooser with the returned roles', async ({ page }) => {
  const other = { workshopId: 'w2', name: 'Second workshop', role: 'Mechanic', memberId: 'm2' };
  const workshops = [workshop, other];
  await identity(page, () => ({ outcome: 'signed-in', session: { ...session, workshops, activeWorkshop: null } }));
  await page.route('**/api/auth/refresh', (route) => {
    expect(route.request().postDataJSON().workshopId).toBe('w2');
    return route.fulfill({ json: { ...session, workshops, activeWorkshop: other } });
  });
  await signIn(page);
  await expect(page.getByRole('button', { name: /Apex Motors.*Owner/ })).toBeVisible();
  await page.getByRole('button', { name: /Second workshop.*Mechanic/ }).click();
  await expect(page).toHaveURL(/\/app\/jobs$/);
});

test('join consumes a single fragment and offers the web or app', async ({ page }) => {
  await identity(page, () => ({ outcome: 'signed-in', session }), (body) => {
    expect(body.handoff).toBe('abc_123');
    expect(page.url()).not.toContain('abc_123');
  });
  await page.goto('/join#abc_123');
  await expect(page.getByRole('link', { name: 'Open the Sankrav Garage app' })).toHaveAttribute('href', '/app-open/android');
  await expect(page.getByRole('link', { name: 'Continue on the web' })).toBeVisible();
  expect(await page.evaluate(() => JSON.stringify(sessionStorage))).not.toContain('abc_123');
});

test('wrong tab and fallback do not start a new sign-in or surface a code', async ({ page }) => {
  await page.goto('/sign-in?complete=1');
  await expect(page.getByText('This sign-in belongs to another tab')).toBeVisible();
  await page.goto('/app-return/android#secret');
  await expect(page.getByText(/Open this link on a phone/)).toBeVisible();
  expect(page.url()).not.toContain('secret');
  expect(await page.content()).not.toContain('secret');
});

for (const [outcome, heading] of [['email-needed', 'Email needed'], ['access-denied', 'Access denied'], ['unavailable', 'Temporarily unavailable']]) {
  test('safe outcome ' + outcome, async ({ page }) => {
    await identity(page, () => ({ outcome }));
    await signIn(page);
    await expect(page.getByRole('heading', { name: heading })).toBeVisible();
    expect(await page.evaluate(() => sessionStorage.length)).toBe(0);
  });
}

test('reads resume automatically after 503 while local work remains intact', async ({ page }) => {
  await identity(page, () => ({ outcome: 'signed-in', session }));
  let tries = 0;
  await page.route('**/api/jobs?**', (route) => ++tries === 1
    ? route.fulfill({ status: 503, headers: { 'Retry-After': '2' }, json: {} })
    : route.fulfill({ json: { jobs: [], ageingAfterDays: 7, timeZone: 'Asia/Kolkata' } }));
  await page.route('**/api/auth/refresh', (route) => route.fulfill({ json: { ...session, refreshToken: 'new-refresh' } }));
  await signIn(page);
  await expect(page.getByText(/Sign-in paused/)).toBeVisible();
  await page.evaluate(() => sessionStorage.setItem('draft', 'saved'));
  await expect(page.getByText('No open jobs yet')).toBeVisible();
  await expect(page.getByText(/Sign-in paused/)).toHaveCount(0);
  expect(await page.evaluate(() => sessionStorage.getItem('draft'))).toBe('saved');
});

test('an enrollment redirect always offers the security portal', async ({ page }) => {
  await identity(page, () => ({}));
  await page.goto('/sign-in?error=mfa_enrollment');
  await expect(page.getByRole('heading', { name: 'Two-step verification needed' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Manage Sankrav Account' })).toHaveAttribute('href', portal + '/Account/Security');
  await page.goto('/app-return/ios#secret');
  await expect(page.getByText(/Open this link on a phone/)).toBeVisible();
  expect(page.url()).not.toContain('secret');
});

test('a shared join first proves membership, then starts a fresh shared sign-in without remembering credentials', async ({ page }) => {
  let joins = 0;
  let starts = 0;
  await identity(page, () => ++joins === 1
    ? { outcome: 'joined', userId: session.user.id, workshopId: workshop.workshopId }
    : { outcome: 'signed-in', session }, (body) => {
      if (++starts === 1) expect(body.handoff).toBe('shared-jump');
      else expect(body).toMatchObject({ forceFresh: true, sharedDevice: true });
    });
  await page.goto('/sign-in');
  await page.getByLabel('Shared phone').check();
  const invitation = page.waitForRequest('**/api/identity/invitation');
  await page.goto('/join#shared-jump');
  expect((await invitation).headers()['x-garage-shared-device']).toBe('true');
  await expect(page.getByRole('link', { name: 'Continue on the web' })).toBeVisible({ timeout: 15_000 });
  expect(starts).toBe(2);
  expect(joins).toBe(2);
  expect(await page.evaluate(() => JSON.parse(sessionStorage.getItem('garage.auth.session.temporary')!).rememberMe)).toBe(false);
  expect(await page.evaluate(() => JSON.stringify(localStorage))).not.toContain('ref-owner');
});

test('a refused Owner invitation asks for the original email after enrolment', async ({ page }) => {
  await identity(page, () => ({ outcome: 'second-factor-needed' }));
  await page.goto('/join#inv-owner');
  await expect(page.getByText('Reopen the invitation in your email to continue.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Continue', exact: true })).toHaveCount(0);
});
