import { type BrowserContext, type Page, type Request, expect, test } from '@playwright/test';

// Phone width, English, with the phone's location allowed: photos carry the device fix as evidence.
test.use({
  viewport: { width: 360, height: 800 },
  locale: 'en-IN',
  permissions: ['geolocation'],
  geolocation: { latitude: 9.9312, longitude: 76.2673, accuracy: 12 },
});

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

const JOB = {
  id: 'j1',
  jobNumber: '1042',
  mode: 'Standalone',
  workStatus: 'Open',
  delayReason: 'None',
  revision: 1,
  customerId: 'c3',
  vehicleId: 'v3',
  customerName: 'Anu Kumar',
  customerPhone: '+91 98470 12345',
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
};

interface Upload {
  readonly id: string;
  readonly fields: Record<string, string>;
  readonly photoBytes: number;
}

/** Reads the text fields of a multipart body; file parts are only measured. */
function readForm(request: Request): { fields: Record<string, string>; photoBytes: number } {
  const body = request.postDataBuffer() ?? Buffer.alloc(0);
  const boundary = /boundary=(.+)$/.exec(request.headers()['content-type'] ?? '')?.[1] ?? '';
  const fields: Record<string, string> = {};
  let photoBytes = 0;
  for (const part of body.toString('latin1').split(`--${boundary}`)) {
    const name = /name="([^"]+)"/.exec(part)?.[1];
    const value = part.slice(part.indexOf('\r\n\r\n') + 4, part.lastIndexOf('\r\n'));
    if (!name) {
      continue;
    }
    if (/filename=/.test(part)) {
      photoBytes = name === 'photo' ? value.length : photoBytes;
    } else {
      fields[name] = value;
    }
  }
  return { fields, photoBytes };
}

/** Set `drop` to make the server unreachable for uploads only (the page itself still loads). */
async function photoServer(page: Page, network = { drop: false }): Promise<Upload[]> {
  const uploads: Upload[] = [];
  const saved: Record<string, unknown>[] = [];
  await page.addInitScript((session) => {
    localStorage.setItem('sg.language', 'en-IN');
    localStorage.setItem('garage.auth.session.local', JSON.stringify(session));
  }, SESSION);
  await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: JOB }));
  await page.route('**/api/jobs/assignees', (route) => route.fulfill({ json: [] }));
  await page.route('**/api/jobs/j1/photos', (route) => route.fulfill({ json: saved }));
  await page.route('**/test-photos/**', (route) => route.fulfill({ contentType: 'image/jpeg', body: Buffer.alloc(0) }));
  await page.route('**/api/jobs/j1/photos/*', async (route) => {
    if (network.drop) {
      await route.abort('internetdisconnected');
      return;
    }
    const id = route.request().url().split('/').pop() ?? '';
    expect(route.request().method()).toBe('PUT');
    const form = readForm(route.request());
    uploads.push({ id, ...form });
    const dto = {
      id,
      jobId: 'j1',
      kind: form.fields['kind'],
      width: 1600,
      height: 1200,
      bytes: form.photoBytes,
      takenAt: form.fields['takenAt'],
      takenAtSource: form.fields['takenAtSource'],
      latitude: Number(form.fields['latitude']),
      longitude: Number(form.fields['longitude']),
      locationAccuracyM: Number(form.fields['locationAccuracyM']),
      locationSource: form.fields['locationSource'],
      uploadedAt: new Date().toISOString(),
      phoneClockLooksWrong: false,
      memberId: 'm1',
      takenByName: 'Asha',
      viewUrl: `/test-photos/${id}`,
      previewUrl: `/test-photos/${id}.preview`,
      linksExpireAt: '2099-01-01T00:00:00Z',
    };
    saved.push(dto);
    await route.fulfill({ status: 201, json: dto });
  });
  return uploads;
}

/** A plain camera-sized JPEG made in the page, so no test file is needed. */
async function cameraJpeg(page: Page): Promise<{ name: string; mimeType: string; buffer: Buffer }> {
  const base64 = await page.evaluate(async () => {
    const canvas = document.createElement('canvas');
    canvas.width = 3000;
    canvas.height = 2250;
    const ctx = canvas.getContext('2d');
    if (ctx) {
      const gradient = ctx.createLinearGradient(0, 0, 3000, 2250);
      gradient.addColorStop(0, '#345');
      gradient.addColorStop(1, '#c84');
      ctx.fillStyle = gradient;
      ctx.fillRect(0, 0, 3000, 2250);
    }
    return canvas.toDataURL('image/jpeg', 0.95).split(',')[1] ?? '';
  });
  return { name: 'IMG_0001.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(base64, 'base64') };
}

async function expectNoHorizontalOverflow(page: Page): Promise<void> {
  const width = await page.evaluate(() => document.scrollingElement?.scrollWidth ?? 0);
  expect(width).toBeLessThanOrEqual(360);
}

async function goOffline(context: BrowserContext, page: Page, offline: boolean): Promise<void> {
  await context.setOffline(offline);
  await page.evaluate((off) => window.dispatchEvent(new Event(off ? 'offline' : 'online')), offline);
}

test.describe('Stage 3 photos and the phone queue at 360x800', () => {
  for (const status of ['Delivered', 'Cancelled'] as const) {
    test(`${status} jobs show saved photos without upload or removal controls`, async ({ page }) => {
      const uploads = await photoServer(page);
      await page.goto('/app/jobs/j1?photos=intake');
      await page.getByTestId('photo-camera-input').setInputFiles(await cameraJpeg(page));
      await expect(page.getByTestId('photo-tile-saved')).toBeVisible();
      await page.route('**/api/jobs/j1', (route) =>
        route.fulfill({ json: { ...JOB, workStatus: status, allowedStatuses: [] } }),
      );
      await page.reload();
      await expect(page.getByTestId('photo-folders')).toBeVisible();
      for (const action of ['photo-camera-input', 'photo-gallery-input', 'photo-guide', 'photo-take', 'photo-gallery']) {
        await expect(page.getByTestId(action)).toHaveCount(0);
      }
      await page.getByTestId('photo-tile-saved').click();
      await expect(page.getByTestId('photo-viewer')).toBeVisible();
      await expect(page.getByTestId('photo-remove')).toHaveCount(0);
      expect(uploads).toHaveLength(1);
    });
  }

  test('flow 1: intake photos are prompted after the job opens and upload as each one is taken', async ({ page }) => {
    const uploads = await photoServer(page);
    await page.goto('/app/jobs/j1?photos=intake');

    const prompt = page.getByTestId('photo-guide-prompt');
    await expect(prompt).toContainText('Photograph the fuel gauge');
    await expect(page.getByTestId('photo-guide')).toContainText('Step 1 of 6');
    await expect(page.getByTestId('photo-location-note')).toBeVisible();
    await expectNoHorizontalOverflow(page);

    await page.getByTestId('photo-camera-input').setInputFiles(await cameraJpeg(page));
    await expect(prompt).toContainText('Photograph the front');
    await expect(page.getByTestId('photo-tile-saved')).toHaveCount(1);

    expect(uploads).toHaveLength(1);
    const [first] = uploads;
    expect(first.fields['kind']).toBe('FuelGauge');
    expect(first.fields['sha256']).toMatch(/^[0-9a-f]{64}$/);
    expect(first.fields['takenAtSource']).toBe('Device');
    expect(first.fields['locationSource']).toBe('Device');
    expect(Number(first.fields['latitude'])).toBeCloseTo(9.9312, 3);
    expect(first.photoBytes).toBeGreaterThan(10_000);
    expect(first.photoBytes).toBeLessThanOrEqual(2_000_000);

    for (let i = 0; i < 5; i++) {
      await page.getByTestId('photo-guide-skip').click();
    }
    await page.getByTestId('photo-guide-done').click();
    await expect(page).toHaveURL(/\/app\/jobs\/j1$/);
    await expect(page.getByTestId('photo-guide')).toHaveCount(0);
    await expect(page.getByTestId('photo-tile-saved')).toHaveCount(1);
    await expectNoHorizontalOverflow(page);
  });

  test('flow 2: with no network the photo waits on the phone, sign-out warns, and it uploads when back', async ({
    page,
    context,
  }) => {
    const network = { drop: false };
    const uploads = await photoServer(page, network);
    await page.goto('/app/jobs/j1?photos=intake');
    await expect(page.getByTestId('photo-guide-prompt')).toBeVisible();
    const jpeg = await cameraJpeg(page);
    await page.getByTestId('photo-guide-skip').click();
    for (let i = 0; i < 5; i++) {
      await page.getByTestId('photo-guide-skip').click();
    }
    await page.getByTestId('photo-guide-done').click();

    await goOffline(context, page, true);
    await page.getByTestId('photo-gallery-input').setInputFiles([jpeg, { ...jpeg, name: 'IMG_0002.jpg' }]);
    // Picked under All, so the phone asks what the photos show before saving them.
    await page.getByTestId('photo-ask-kind').locator('[data-kind="Outside"]').click();
    await expect(page.getByTestId('photo-tile-waiting')).toHaveCount(2);
    const folders = page.getByTestId('photo-folders');
    await expect(folders).toContainText('All · 2');
    await expect(folders).toContainText('Outside · 2');
    await folders.getByText('Damage', { exact: true }).click();
    await expect(page.getByTestId('photo-tile-waiting')).toHaveCount(0);
    await expect(page.getByTestId('photo-empty')).toContainText('No Damage photos yet.');
    // At 360 px not every category fits: an arrow shows there is more, and tapping it scrolls there.
    await expect(page.getByTestId('scroll-hint-left')).toHaveCount(0);
    await page.getByTestId('scroll-hint-right').click();
    await expect(page.getByTestId('scroll-hint-left')).toBeVisible();
    await expect(folders.getByText('Other', { exact: true })).toBeInViewport();
    await folders.getByText('All · 2').click();
    await expect(page.getByTestId('photo-tile-waiting')).toHaveCount(2);
    await expect(page.getByTestId('outbox-waiting')).toContainText('2 waiting to upload');
    await expect(page.getByTestId('outbox-bar')).toContainText('No network');
    await expectNoHorizontalOverflow(page);

    await page.getByRole('button', { name: 'Workshop menu' }).click();
    await page.getByRole('banner').getByTestId('sign-out-button').click();
    await expect(page.getByText('Not uploaded yet')).toBeVisible();
    await page.getByRole('button', { name: 'Stay signed in' }).click();
    await expect(page).toHaveURL(/\/app\/jobs\/j1$/);

    // The network is back but the server cannot be reached: both stay Waiting, and a reload keeps them,
    // because they live in IndexedDB rather than in memory.
    network.drop = true;
    await goOffline(context, page, false);
    await page.reload();
    await expect(page.getByTestId('outbox-waiting')).toContainText('2 waiting to upload');
    expect(uploads).toHaveLength(0);

    network.drop = false;
    await page.evaluate(() => window.dispatchEvent(new Event('online')));
    await expect(page.getByTestId('outbox-bar')).toHaveCount(0);
    expect(uploads).toHaveLength(2);
    expect(new Set(uploads.map((u) => u.id)).size).toBe(2);
    expect(uploads.every((u) => u.fields['kind'] === 'Outside')).toBe(true);

    // A photo taken inside a category goes straight into it, without the question.
    await page.getByRole('button', { name: 'Photos' }).click();
    await page.getByTestId('photo-folders').getByText('Damage', { exact: true }).click();
    await page.getByTestId('photo-camera-input').setInputFiles({ ...jpeg, name: 'IMG_0003.jpg' });
    await expect.poll(() => uploads.length).toBe(3);
    expect(uploads[2]?.fields['kind']).toBe('Damage');
    await expect(page.getByTestId('photo-ask-kind')).toHaveCount(0);
  });

  test('flow 3: the photo prompts and the waiting bar fit a phone in Malayalam', async ({ page, context }) => {
    await photoServer(page);
    await page.addInitScript(() => localStorage.setItem('sg.language', 'ml-IN'));
    await page.goto('/app/jobs/j1?photos=intake');
    await expect(page.getByTestId('photo-guide-prompt')).toBeVisible();
    await expectNoHorizontalOverflow(page);
    const jpeg = await cameraJpeg(page);
    await goOffline(context, page, true);
    await page.getByTestId('photo-camera-input').setInputFiles(jpeg);
    await expect(page.getByTestId('outbox-bar')).toBeVisible();
    await expect(page.getByTestId('photo-tile-waiting')).toHaveCount(1);
    await expectNoHorizontalOverflow(page);
    await page.screenshot({ path: test.info().outputPath('photos-ml.png'), fullPage: true });
    await goOffline(context, page, false);
  });
});
