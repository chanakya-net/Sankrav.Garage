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

const setupSession = { ...session, activeWorkshop: null, workshops: [], ownerVerified: false };
const verified = { ...session, ownerVerified: true };
const workshopInput = { name: 'Apex Motors', phone: '+919876543210', address: '42 Ring Road' };

async function fillWorkshop(page: Page) {
  await expect(page).toHaveURL(/\/workshop-setup$/);
  await page.locator('#workshop-name').fill(workshopInput.name);
  await page.locator('#workshop-phone').fill(workshopInput.phone);
  await page.locator('#workshop-address').fill(workshopInput.address);
}

async function create(page: Page) {
  await page.getByRole('button', { name: 'Create workshop' }).click();
}

for (const fallback of [false, true]) {
  test('one Create tap completes guided Owner verification, proactive=' + !fallback, async ({ page }) => {
    let guided = false;
    const calls: string[] = [];
    await identity(page, () => ({ outcome: 'signed-in', session: { ...setupSession, ownerVerified: fallback || guided } }),
      (body) => {
        expect(body.forceFresh).toBe(false);
        expect(body.sharedDevice).toBe(false);
        guided = body.requireMfa === true;
      });
    await page.route('**/api/workshops', (route) => {
      const payload = route.request().postDataJSON();
      expect(payload).toMatchObject(workshopInput);
      expect(payload.requestKey).toMatch(/^[a-f0-9-]{36}$/);
      calls.push(payload.requestKey);
      return guided ? route.fulfill({ status: 201, json: { workshop: { id: 'w1' }, session: verified } })
        : route.fulfill({ status: 403, json: { code: 'second-factor-needed' } });
    });
    await signIn(page);
    await fillWorkshop(page);
    if (!fallback) await expect(page.getByText(/As the workshop owner/)).toBeVisible();
    await create(page);
    await expect(page).toHaveURL(/\/app\/jobs$/, { timeout: 12_000 });
    expect(calls.length).toBe(fallback ? 2 : 1);
    expect(new Set(calls).size).toBe(1);
    expect(await page.evaluate(() => sessionStorage.getItem('garage.workshop-setup-draft'))).toBeNull();
  });
}

for (const outcome of ['restart', 'unavailable', 'second-factor-needed']) {
  test('Owner flow keeps editable details without automatic resubmission after ' + outcome, async ({ page }) => {
    let starts = 0;
    await identity(page, () => starts === 1 ? { outcome: 'signed-in', session: setupSession } : { outcome, userId: 'u1' },
      () => { starts++; });
    await signIn(page);
    await fillWorkshop(page);
    await create(page);
    await expect(page.getByText(/Your workshop details are still here/)).toBeVisible({ timeout: 12_000 });
    await expect(page.locator('#workshop-phone')).toHaveValue(workshopInput.phone);
    await page.locator('#workshop-name').fill('Editable');
    expect(starts).toBe(2);
  });
}

test('a strong sign-in for a different user cannot create a workshop from a pending action', async ({ page }) => {
  let guided = false;
  let writes = 0;
  await identity(page, () => ({ outcome: 'signed-in', session: guided ?
    { ...setupSession, ownerVerified: true, user: { ...session.user, id: 'another-user' } } : setupSession }),
    (body) => { guided = body.requireMfa === true; });
  await page.route('**/api/workshops', (route) => { writes++; return route.abort(); });
  await signIn(page);
  await fillWorkshop(page);
  await create(page);
  await expect(page.getByRole('heading', { name: 'Access denied' })).toBeVisible({ timeout: 12_000 });
  expect(writes).toBe(0);
  expect(await page.evaluate(() => sessionStorage.getItem('garage.workshop-setup-draft'))).toBeNull();
});

test('a sole Owner is stepped up once without an extra tap or credential prompt', async ({ page }) => {
  const starts: object[] = [];
  await identity(page, () => starts.length === 1 ? { outcome: 'second-factor-needed', userId: 'u1' }
    : { outcome: 'signed-in', session: verified }, (body) => starts.push(body));
  await signIn(page);
  await expect(page).toHaveURL(/\/app\/jobs$/, { timeout: 12_000 });
  expect(starts).toHaveLength(2);
  expect(starts[1]).toMatchObject({ forceFresh: false, requireMfa: true });
});

test('an Owner selection survives the Account round trip', async ({ page }) => {
  const mechanic = { ...workshop, workshopId: 'w2', name: 'Other', role: 'Mechanic' };
  const workshops = [workshop, mechanic];
  let guided = false;
  await identity(page, () => ({ outcome: 'signed-in', session: { ...setupSession, workshops, ownerVerified: guided } }),
    (body) => { guided = body.requireMfa === true; });
  await page.route('**/api/auth/refresh', (route) => {
    expect(guided).toBe(true);
    expect(route.request().postDataJSON().workshopId).toBe('w1');
    return route.fulfill({ json: { ...verified, workshops } });
  });
  await signIn(page);
  await page.getByRole('button', { name: /Apex Motors.*Owner/ }).click();
  await expect(page).toHaveURL(/\/app\/jobs$/, { timeout: 12_000 });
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
  let starts = 0;
  await identity(page, () => starts === 1
    ? { outcome: 'joined', userId: session.user.id, workshopId: workshop.workshopId }
    : { outcome: 'signed-in', session }, (body) => {
      if (++starts === 1) expect(body.handoff).toBe('abc_123');
      else expect(body).toMatchObject({ returnPage: '/app', forceFresh: false, sharedDevice: false });
      expect(page.url()).not.toContain('abc_123');
    });
  await page.goto('/join#abc_123');
  await expect(page.getByRole('link', { name: 'Open the Sankrav Garage app' }))
    .toHaveAttribute('href', '/app-open/android', { timeout: 15_000 });
  expect(starts).toBe(2);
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

test('membership changed during verification requires an explicit choice', async ({ page }) => {
  let guided = false;
  let switches = 0;
  const other = { ...workshop, memberId: 'm2', workshopId: 'w2', name: 'Other', role: 'Mechanic' };
  await identity(page, () => ({ outcome: 'signed-in', session: {
    ...setupSession, ownerVerified: guided, workshops: [
      guided ? { ...workshop, memberId: 'replacement', role: 'Adviser' } : workshop, other,
    ],
  } }), (body) => { guided = body.requireMfa === true; });
  await page.route('**/api/auth/refresh', (route) => { switches++; return route.abort(); });
  await signIn(page);
  await page.getByRole('button', { name: /Apex Motors.*Owner/ }).click();
  await expect(page.getByRole('button', { name: /Apex Motors.*Adviser/ })).toBeVisible({ timeout: 12_000 });
  expect(switches).toBe(0);
});

test('an existing membership on return blocks a second workshop creation', async ({ page }) => {
  let guided = false;
  let writes = 0;
  await identity(page, () => ({ outcome: 'signed-in', session: guided ? verified : setupSession }),
    (body) => { guided = body.requireMfa === true; });
  await page.route('**/api/workshops', (route) => { writes++; return route.abort(); });
  await signIn(page);
  await fillWorkshop(page);
  await create(page);
  await expect(page.getByRole('button', { name: /Apex Motors.*Owner/ })).toBeVisible({ timeout: 12_000 });
  expect(writes).toBe(0);
});

test('shared invitation steps up the selected Owner membership and returns to the join choices', async ({ page }) => {
  let starts = 0;
  let refreshes = 0;
  const other = { ...workshop, memberId: 'm2', workshopId: 'w2', name: 'Other', role: 'Mechanic' };
  const workshops = [other, workshop];
  await identity(page, () => {
    if (starts === 1) return { outcome: 'joined', userId: session.user.id, workshopId: workshop.workshopId };
    return { outcome: 'signed-in', session: { ...setupSession, workshops, ownerVerified: starts === 3 } };
  }, (body) => {
    if (++starts === 3) expect(body).toMatchObject({ requireMfa: true, sharedDevice: true, forceFresh: true });
  });
  await page.route('**/api/auth/refresh', (route) => {
    refreshes++;
    expect(route.request().postDataJSON().workshopId).toBe('w1');
    return route.fulfill({ json: { ...verified, workshops } });
  });
  await page.goto('/sign-in');
  await page.getByLabel('Shared phone').check();
  await page.goto('/join#step-up');
  await expect(page.getByRole('link', { name: 'Continue on the web' })).toBeVisible({ timeout: 20_000 });
  expect(starts).toBe(3);
  expect(refreshes).toBe(1);
});

test('a late session change cannot silently complete another workshop creation', async ({ page }) => {
  let writes = 0;
  let guided = false;
  await identity(page, () => {
    const initial = { ...setupSession, familyId: 'original' };
    return { outcome: 'signed-in', session: guided ? { ...initial, ownerVerified: true, familyId: 'new' } : initial };
  }, (body) => { guided = body.requireMfa === true; });
  await page.addInitScript(() => {
    if (location.pathname !== '/sign-in' || !location.search) return;
    const value = sessionStorage.getItem('garage.auth.session.temporary');
    if (value) sessionStorage.setItem('garage.auth.session.temporary', JSON.stringify({ ...JSON.parse(value), familyId: 'another' }));
  });
  await page.route('**/api/workshops', (route) => { writes++; return route.abort(); });
  await signIn(page);
  await fillWorkshop(page);
  await create(page);
  await expect(page.getByText(/Your workshop details are still here/)).toBeVisible({ timeout: 12_000 });
  expect(writes).toBe(0);
});

test('cancelling sole Owner verification releases the tab for another user', async ({ page }) => {
  const starts: Record<string, unknown>[] = [];
  await identity(page, () => {
    if (starts.length === 1) return { outcome: 'second-factor-needed', userId: session.user.id };
    if (starts.length === 2) return { outcome: 'restart' };
    return { outcome: 'signed-in', session: { ...session, user: { ...session.user, id: 'different', displayName: 'Ravi' },
      activeWorkshop: { ...workshop, role: 'Mechanic' } } };
  }, (body) => starts.push(body));
  await signIn(page);
  await expect(page.getByRole('heading', { name: 'Start again' })).toBeVisible({ timeout: 12_000 });
  await page.getByRole('button', { name: button }).click();
  await expect(page.getByText(/Ravi/)).toBeVisible();
  expect(starts.map(body => !!body.requireMfa)).toEqual([false, true, false]);
});

test('cancel returns to the current remembered workshop with a notice', async ({ page }) => {
  const prior = { ...workshop, memberId: 'm2', workshopId: 'w2', name: 'Current workshop', role: 'Mechanic' };
  let guided = false;
  await identity(page, () => guided ? { outcome: 'restart' } : { outcome: 'signed-in', session: {
    ...setupSession, familyId: 'original', workshops: [workshop, prior], activeWorkshop: prior,
  } }, body => { guided = !!body.requireMfa; });
  await page.goto('/sign-in');
  await page.getByLabel('Keep me signed in on this device').check();
  await page.getByRole('button', { name: button }).click();
  await page.getByRole('button', { name: /Apex Motors.*Owner/ }).click();
  await expect(page.getByText(/Workshop switch cancelled/)).toBeVisible({ timeout: 12_000 });
  await expect(page).toHaveURL(/\/app\/jobs$/);
  await expect(page.getByRole('banner').getByText('Current workshop')).toBeVisible();
});

test('a replaced remembered family cannot silently complete an Owner action', async ({ page }) => {
  let writes = 0;
  let guided = false;
  await identity(page, () => ({ outcome: 'signed-in', session: {
    ...setupSession, familyId: guided ? 'new' : 'first', ownerVerified: guided,
  } }), (body) => { guided = !!body.requireMfa; });
  await page.route('**/api/workshops', route => { writes++; return route.abort(); });
  await page.goto('/sign-in');
  await page.getByLabel('Keep me signed in on this device').check();
  await page.getByRole('button', { name: button }).click();
  await fillWorkshop(page);
  await page.evaluate(() => new Promise<void>((resolve, reject) => {
    const db = indexedDB.open('sankrav-garage');
    db.onsuccess = () => {
      const tx = db.result.transaction('auth', 'readwrite');
      const store = tx.objectStore('auth');
      const saved = store.get('remembered');
      saved.onsuccess = () => store.put({ ...saved.result, familyId: 'second' }, 'remembered');
      tx.oncomplete = () => resolve();
      tx.onabort = () => reject(tx.error);
    };
  }));
  await create(page);
  await expect(page.getByText(/Your workshop details are still here/)).toBeVisible({ timeout: 12_000 });
  expect(writes).toBe(0);
});

test('after MFA a create failure shows the API message, not a verification error, and retries the same operation', async ({ page }) => {
  let guided = false;
  const keys: string[] = [];
  await identity(page, () => ({ outcome: 'signed-in', session: {
    ...setupSession, familyId: guided ? 'new' : 'previous', ownerVerified: guided,
  } }), body => { guided = !!body.requireMfa; });
  await page.route('**/api/workshops', route => {
    keys.push(route.request().postDataJSON().requestKey);
    return keys.length === 1 ? route.fulfill({ status: 409, json: { title: 'Workshop limit reached' } })
      : route.fulfill({ status: 201, json: { session: verified, workshop: { id: 'w1' } } });
  });
  await page.goto('/sign-in');
  await page.getByLabel('Keep me signed in on this device').check();
  await page.getByRole('button', { name: button }).click();
  await fillWorkshop(page);
  await create(page);
  await expect(page.getByText('Workshop limit reached')).toBeVisible({ timeout: 12_000 });
  await expect(page.locator('#workshop-name')).toHaveValue(workshopInput.name);
  expect(keys).toHaveLength(1);
  await create(page);
  await expect(page).toHaveURL(/\/app\/jobs$/);
  expect(keys).toEqual([keys[0], keys[0]]);
});
