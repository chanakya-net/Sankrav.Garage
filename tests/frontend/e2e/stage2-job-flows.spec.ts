import { type Page, type Route, expect, test } from '@playwright/test';

// Long-word language at phone width: Malayalam, persisted the same way the language switcher does.
test.use({ viewport: { width: 360, height: 800 }, locale: 'ml-IN' });

const SESSION = {
  accessToken: 'jwt-adviser',
  refreshToken: 'ref-adviser',
  expiresAt: '2099-01-01T00:00:00Z',
  refreshTokenExpiresAt: '2099-01-14T00:00:00Z',
  sessionId: 'sess-adviser',
  rememberMe: true,
  user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Adviser', memberId: 'm1' },
  workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Adviser', memberId: 'm1' }],
};

const SHARED_PHONE = '+91 98470 12345';
const RAVI = {
  id: 'c1',
  name: 'Ravi Kumar',
  phone: SHARED_PHONE,
  createdAt: '2026-12-01T00:00:00Z',
  vehicles: [{ id: 'v1', customerId: 'c1', registrationNumber: 'KL07AB1234', makeModel: 'Maruti Swift', lastOdometerKm: 42000 }],
};
const MEERA = {
  id: 'c2',
  name: 'Meera Kumar',
  phone: SHARED_PHONE,
  createdAt: '2026-12-02T00:00:00Z',
  vehicles: [{ id: 'v2', customerId: 'c2', registrationNumber: 'KL07CD5678', makeModel: null, lastOdometerKm: 15000 }],
};

function jobDetail(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'j1',
    jobNumber: '1042',
    mode: 'Standalone',
    workStatus: 'Open',
    delayReason: 'None',
    revision: 1,
    customerId: 'c3',
    vehicleId: 'v3',
    customerName: 'Anu Kumar',
    customerPhone: SHARED_PHONE,
    registrationNumber: 'KL07EF9012',
    makeModel: 'Hyundai i20',
    openedAt: '2026-12-16T04:30:00Z',
    updatedAt: '2026-12-16T04:30:00Z',
    expectedHandover: null,
    timeZone: 'Asia/Kolkata',
    intake: { odometerKm: 30500, fuelLevel: 3, complaint: 'Brake noise', requestedWork: null, belongings: null, existingDamage: null },
    assignee: null,
    previousOdometerKm: null,
    notes: [],
    allowedStatuses: ['InProgress', 'Cancelled'],
    ...overrides,
  };
}

async function signedInPhone(page: Page): Promise<void> {
  await page.addInitScript((session) => {
    localStorage.setItem('sg.language', 'ml-IN');
    localStorage.setItem('garage.auth.session.local', JSON.stringify(session));
  }, SESSION);
  await page.route('**/api/jobs?**', (route) =>
    route.fulfill({ json: { timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] } }),
  );
  await page.route('**/api/jobs/j1/history', (route) => route.fulfill({ json: [] }));
  await page.route('**/api/jobs/assignees', (route) =>
    route.fulfill({ json: [{ memberId: 'm2', displayName: 'Manoj', role: 'Mechanic' }] }),
  );
}

async function expectNoHorizontalOverflow(page: Page): Promise<void> {
  const width = await page.evaluate(() => document.scrollingElement?.scrollWidth ?? 0);
  expect(width).toBeLessThanOrEqual(360);
}

function json(route: Route): Record<string, unknown> {
  return route.request().postDataJSON() as Record<string, unknown>;
}

test.describe('Stage 2 job book and intake at 360x800 in Malayalam', () => {
  test('flow 1: open a job at intake with shared-phone matches, new customer and vehicle', async ({ page }) => {
    await signedInPhone(page);
    const jobPosts: Record<string, unknown>[] = [];

    await page.route('**/api/customers?**', async (route) => {
      const term = new URL(route.request().url()).searchParams.get('search') ?? '';
      await route.fulfill({ json: term.includes('98470') ? [RAVI, MEERA] : [] });
    });
    await page.route('**/api/customers', async (route) => {
      expect(route.request().method()).toBe('POST');
      expect(json(route)).toEqual({ name: 'Anu Kumar', phone: SHARED_PHONE, email: null });
      await route.fulfill({ status: 201, json: { ...RAVI, id: 'c3', name: 'Anu Kumar', email: null, vehicles: [] } });
    });
    await page.route('**/api/vehicles', async (route) => {
      expect(json(route)).toMatchObject({ customerId: 'c3', registrationNumber: 'KL07EF9012' });
      await route.fulfill({
        status: 201,
        json: { id: 'v3', customerId: 'c3', registrationNumber: 'KL07EF9012', makeModel: 'Hyundai i20', lastOdometerKm: null },
      });
    });
    await page.route('**/api/jobs', async (route) => {
      jobPosts.push(json(route));
      await route.fulfill({ status: 201, json: jobDetail() });
    });
    await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: jobDetail() }));

    await page.goto('/app/jobs');
    await expect(page.getByTestId('new-job-button')).toContainText('പുതിയ ജോലി');
    await expectNoHorizontalOverflow(page);
    await page.getByTestId('new-job-button').click();
    await expect(page).toHaveURL(/\/app\/jobs\/new$/);

    // Search shows both customers sharing one phone, each with their vehicles.
    await page.getByTestId('customer-search').fill('98470');
    await expect(page.getByTestId('customer-result')).toHaveCount(2);
    await expect(page.getByText('KL07AB1234')).toBeVisible();
    await expect(page.getByText('KL07CD5678')).toBeVisible();
    await expectNoHorizontalOverflow(page);

    // New customer with the same phone: existing matches are shown first; staff choose to create.
    await page.getByTestId('new-customer').click();
    await page.getByTestId('new-customer-name').fill('Anu Kumar');
    await page.getByTestId('new-customer-phone').fill(SHARED_PHONE);
    await page.getByTestId('save-customer').click();
    await expect(page.getByTestId('phone-matches')).toBeVisible();
    await expect(page.getByTestId('phone-match')).toHaveCount(2);
    await expectNoHorizontalOverflow(page);
    await page.getByTestId('create-customer-anyway').click();

    await page.getByTestId('new-vehicle-registration').fill('KL07EF9012');
    await page.getByTestId('new-vehicle-make').fill('Hyundai i20');
    await page.getByTestId('save-vehicle').click();

    // Intake: numeric odometer, fuel gauge, complaint. Nothing else blocks opening.
    await expect(page.getByTestId('intake-selection')).toContainText('Anu Kumar');
    await expect(page.getByTestId('intake-odometer')).toHaveAttribute('inputmode', 'numeric');
    await page.getByTestId('intake-odometer').fill('30500');
    await page.getByTestId('fuel-gauge').locator('[data-step="3"]').click();
    await page.getByTestId('intake-complaint').fill('Brake noise');
    await expectNoHorizontalOverflow(page);
    await page.getByTestId('open-job').click();

    // The job opens on the intake photo prompts (stage 3).
    await expect(page).toHaveURL(/\/app\/jobs\/j1\?photos=intake$/);
    await expect(page.getByTestId('job-number')).toContainText('1042');
    await expectNoHorizontalOverflow(page);
    expect(jobPosts).toHaveLength(1);
    expect(jobPosts[0]).toMatchObject({
      customerId: 'c3',
      vehicleId: 'v3',
      intake: { odometerKm: 30500, fuelLevel: 3, complaint: 'Brake noise' },
    });
    expect(typeof jobPosts[0]['requestKey']).toBe('string');
  });

  test('flow 2: a lost reply is retried with the same request key and opens one job', async ({ page }) => {
    await signedInPhone(page);
    const keys: string[] = [];
    const jobsByKey = new Map<string, Record<string, unknown>>();

    await page.route('**/api/customers?**', (route) => route.fulfill({ json: [RAVI, MEERA] }));
    await page.route('**/api/jobs', async (route) => {
      const key = String(json(route)['requestKey']);
      keys.push(key);
      if (!jobsByKey.has(key)) {
        jobsByKey.set(key, jobDetail({ customerId: 'c1', vehicleId: 'v1', customerName: 'Ravi Kumar' }));
      }
      if (keys.length === 1) {
        await route.abort('connectionreset'); // saved on the server, reply lost on the way back
        return;
      }
      await route.fulfill({ status: 200, json: jobsByKey.get(key) });
    });
    await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: jobDetail({ customerName: 'Ravi Kumar' }) }));

    await page.goto('/app/jobs/new');
    await page.getByTestId('customer-search').fill('98470');
    await page.getByTestId('pick-vehicle').first().click();
    await page.getByTestId('intake-odometer').fill('41000');
    await expect(page.getByTestId('odometer-warning')).toBeVisible(); // lower than last visit: warning only
    await page.getByTestId('open-job').click();
    await expect(page.getByTestId('open-job')).toBeEnabled();
    await expect(page).toHaveURL(/\/app\/jobs\/new$/);
    await expectNoHorizontalOverflow(page);

    await page.getByTestId('open-job').click();
    await expect(page).toHaveURL(/\/app\/jobs\/j1\?photos=intake$/);
    expect(keys).toHaveLength(2);
    expect(keys[1]).toBe(keys[0]);
    expect(jobsByKey.size).toBe(1);
  });

  test('flow 4: two people change one job; both versions shown and mine is re-applied', async ({ page }) => {
    await signedInPhone(page);
    const intakeBodies: Record<string, unknown>[] = [];
    const theirs = jobDetail({ revision: 6, expectedHandover: '2026-12-20' });

    await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: jobDetail({ revision: 5 }) }));
    await page.route('**/api/jobs/j1/intake', async (route) => {
      const body = json(route);
      intakeBodies.push(body);
      if (body['expectedRevision'] === 5) {
        await route.fulfill({
          status: 409,
          contentType: 'application/problem+json',
          body: JSON.stringify({ status: 409, code: 'Job.RevisionConflict', title: 'Conflict', traceId: 't1', current: theirs }),
        });
        return;
      }
      const intake = body['intake'] as Record<string, unknown>;
      await route.fulfill({ json: { ...theirs, revision: 7, intake } });
    });

    await page.goto('/app/jobs/j1');
    await expect(page.getByTestId('job-number')).toContainText('1042');
    await page.getByTestId('edit-intake').click();
    await page.getByTestId('intake-complaint').fill('Brake noise and pulling to the left');
    await expectNoHorizontalOverflow(page);
    await page.getByTestId('save-intake').click();

    const dialog = page.getByTestId('conflict-dialog');
    await expect(dialog).toBeVisible();
    const complaintRow = page.getByTestId('conflict-row-complaint');
    await expect(complaintRow).toHaveAttribute('data-differs', 'true');
    await expect(complaintRow.getByTestId('conflict-mine')).toContainText('Brake noise and pulling to the left');
    await expect(complaintRow.getByTestId('conflict-theirs')).toContainText('Brake noise');
    await expect(page.getByTestId('conflict-row-expectedHandover')).toHaveAttribute('data-differs', 'true');
    await expect(page.getByTestId('conflict-row-odometerKm')).toHaveAttribute('data-differs', 'false');
    await expectNoHorizontalOverflow(page);

    await page.getByTestId('conflict-apply-mine').click();
    await expect(dialog).toHaveCount(0);
    await expect(page.getByTestId('intake-value-complaint')).toContainText('Brake noise and pulling to the left');
    expect(intakeBodies.map((b) => b['expectedRevision'])).toEqual([5, 6]);
    expect((intakeBodies[1]['intake'] as Record<string, unknown>)['complaint']).toBe('Brake noise and pulling to the left');
    await expectNoHorizontalOverflow(page);
  });
});
