import { type Page, type Route, expect, test } from '@playwright/test';

test.use({ viewport: { width: 360, height: 800 }, locale: 'en-IN' });

const OWNER_SESSION = {
  accessToken: 'jwt-owner',
  refreshToken: 'ref-owner',
  expiresAt: '2099-01-01T00:00:00Z',
  refreshTokenExpiresAt: '2099-01-14T00:00:00Z',
  sessionId: 'sess-owner',
  rememberMe: true,
  user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
  workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' }],
};

const JOB = {
  id: 'j1',
  jobNumber: '1042',
  mode: 'Standalone',
  workStatus: 'Open',
  delayReason: 'None',
  revision: 2,
  customerId: 'c1',
  vehicleId: 'v1',
  customerName: 'Ravi Kumar',
  customerPhone: '+91 98470 12345',
  customerEmail: 'ravi.customer@gmail.com',
  registrationNumber: 'KL07EF9012',
  makeModel: 'Hyundai i20',
  openedAt: '2026-12-16T04:30:00Z',
  updatedAt: '2026-12-16T04:30:00Z',
  expectedHandover: null,
  timeZone: 'Asia/Kolkata',
  intake: {
    odometerKm: 30500,
    fuelLevel: 3,
    complaint: 'Brake noise on turns',
    requestedWork: 'Front brake pad check',
    belongings: 'Spare wheel',
    existingDamage: 'Left fender scratch',
  },
  assignee: null,
  previousOdometerKm: null,
  notes: [],
  allowedStatuses: ['InProgress', 'Cancelled'],
};

const PHOTO = {
  id: 'p1',
  jobId: 'j1',
  kind: 'Damage',
  width: 1200,
  height: 900,
  bytes: 82000,
  takenAt: '2026-12-16T04:32:00Z',
  takenAtSource: 'Device',
  latitude: null,
  longitude: null,
  locationAccuracyM: null,
  locationSource: 'None',
  uploadedAt: '2026-12-16T04:32:10Z',
  phoneClockLooksWrong: false,
  memberId: 'm1',
  takenByName: 'Asha',
  viewUrl: '/test-photos/p1',
  previewUrl: '/test-photos/p1.preview',
  linksExpireAt: '2099-01-01T00:00:00Z',
};

const PREVIEW = {
  language: 'en-IN',
  content: {
    workshop: { name: 'Apex Motors', phone: '+91 98470 00001', address: '42 Ring Road, Kochi' },
    jobNumber: '1042',
    openedAt: '2026-12-16T04:30:00Z',
    customerName: 'Ravi Kumar',
    customerPhone: '+91 98470 12345',
    vehicleRegistration: 'KL07EF9012',
    vehicleMakeModel: 'Hyundai i20',
    odometerKm: 30500,
    fuelLevel: 3,
    complaint: 'Brake noise on turns',
    requestedWork: 'Front brake pad check',
    belongings: 'Spare wheel',
    existingDamage: 'Left fender scratch',
    photos: [{ sourcePhotoId: 'p1', kind: 'Damage', takenAt: '2026-12-16T04:32:00Z', sortOrder: 0 }],
  },
  photos: [{ sourcePhotoId: 'p1', kind: 'Damage', takenAt: '2026-12-16T04:32:00Z', url: '/test-photos/p1' }],
};

function json(route: Route): Record<string, unknown> {
  return route.request().postDataJSON() as Record<string, unknown>;
}

async function expectNoHorizontalOverflow(page: Page): Promise<void> {
  const width = await page.evaluate(() => document.scrollingElement?.scrollWidth ?? 0);
  expect(width).toBeLessThanOrEqual(360);
}

test.describe('Stage 4 shared documents at 360x800', () => {
  test('flow 1: staff previews, freezes an intake receipt, shares link with access-code notice, resends, and revokes', async ({
    page,
  }) => {
    const versions: Record<string, unknown>[] = [];
    const links: Record<string, unknown>[] = [];
    let sharedLogged = false;
    let resent = false;
    let revoked = false;

    await page.addInitScript((session) => {
      localStorage.setItem('sg.language', 'en-IN');
      localStorage.setItem('garage.auth.session.local', JSON.stringify(session));
      Object.defineProperty(navigator, 'share', { value: undefined, configurable: true });
      Object.defineProperty(navigator, 'clipboard', {
        value: { writeText: async () => undefined },
        configurable: true,
      });
    }, OWNER_SESSION);

    await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: JOB }));
    await page.route('**/api/jobs/assignees', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/jobs/j1/photos', (route) => route.fulfill({ json: [PHOTO] }));
    await page.route('**/test-photos/**', (route) =>
      route.fulfill({ contentType: 'image/png', body: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64') }),
    );
    await page.route('**/api/jobs/j1/documents', async (route) => {
      if (route.request().method() === 'GET') {
        await route.fulfill({
          json: {
            defaultLanguage: 'en-IN',
            linkDefaults: { linkDefaultDays: 30, deleteAfterDeliveryDefault: true, deleteAfterDeliveryDays: 7 },
            versions: versions.map((v) => ({ ...v, links: [...links] })),
          },
        });
        return;
      }
      const body = json(route);
      expect(body['kind']).toBe('Intake');
      expect(body['expectedRevision']).toBe(2);
      expect(body['photoIds']).toEqual(['p1']);
      const created = {
        id: 'doc-1',
        jobId: 'j1',
        kind: 'Intake',
        version: 1,
        language: body['language'],
        createdByMemberId: 'm1',
        createdByName: 'Asha',
        createdAt: '2026-12-16T05:00:00Z',
        pdfReady: true,
        content: PREVIEW.content,
        links: [],
      };
      versions.splice(0, versions.length, created);
      await route.fulfill({ status: 201, json: created });
    });
    await page.route('**/api/jobs/j1/documents/preview', (route) => route.fulfill({ json: PREVIEW }));
    await page.route('**/api/documents/doc-1/links', async (route) => {
      const body = json(route);
      expect(body['recipientEmail']).toBe('ravi.customer@gmail.com');
      expect(body['expiresInDays']).toBe(30);
      expect(body['deleteAfterDeliveryDays']).toBe(7);
      const link = {
        id: 'lnk-1',
        documentVersionId: 'doc-1',
        recipientEmailMasked: 'r•••@g•••.com',
        createdAt: '2026-12-16T05:05:00Z',
        endsAt: '2027-01-15T05:05:00Z',
        endedAt: null,
        endReason: null,
        deleteAfterDeliveryDays: 7,
        codeEmailStatus: 'Sent',
        lockedUntil: null,
        lockedUntilResend: false,
      };
      links.splice(0, links.length, link);
      await route.fulfill({
        status: 201,
        json: { ...link, url: 'https://garage.local/d/tok-secret-e2e' },
      });
    });
    await page.route('**/api/document-links/lnk-1/shared', async (route) => {
      sharedLogged = true;
      await route.fulfill({ status: 204 });
    });
    await page.route('**/api/document-links/lnk-1/resend-code', async (route) => {
      resent = true;
      await route.fulfill({ json: links[0] });
    });
    await page.route('**/api/document-links/lnk-1', async (route) => {
      expect(route.request().method()).toBe('DELETE');
      revoked = true;
      links[0] = { ...links[0], endedAt: '2026-12-16T05:10:00Z', endReason: 'Revoked' };
      await route.fulfill({ status: 204 });
    });

    await page.goto('/app/jobs/j1');
    await expectNoHorizontalOverflow(page);
    await page.getByRole('button', { name: 'Documents' }).click();
    await expect(page.getByTestId('create-receipt-card')).toBeVisible();
    await expect(page.getByTestId('pick-receipt-photo')).toHaveCount(1);
    await expectNoHorizontalOverflow(page);

    // Preview receipt
    await page.getByTestId('preview-receipt').click();
    await expect(page.getByTestId('receipt-preview')).toContainText('This is not an invoice');
    await expect(page.getByTestId('receipt-preview')).toContainText('KL07EF9012');
    await expectNoHorizontalOverflow(page);

    // Freeze version 1
    await page.getByTestId('save-receipt-version').click();
    await expect(page.getByTestId('document-version')).toHaveCount(1);
    await expect(page.getByTestId('download-document-pdf')).toBeVisible();

    // Create share link and copy fallback
    await page.getByTestId('open-share-panel').click();
    await expect(page.getByTestId('share-recipient-email')).toHaveValue('ravi.customer@gmail.com');
    await page.getByTestId('create-share-link').click();
    await expect(page.getByTestId('code-email-notice')).toContainText('access code by email');
    await expect(page.getByTestId('created-link-url')).toContainText('/d/tok-secret-e2e');
    await page.getByTestId('copy-share-link').click();
    await expect.poll(() => sharedLogged).toBe(true);
    await expectNoHorizontalOverflow(page);

    // Resend access code
    await page.getByTestId('resend-access-code').click();
    await expect.poll(() => resent).toBe(true);

    // Revoke link with confirmation dialog warning
    await page.getByTestId('revoke-link').click();
    await expect(page.getByText('Copies already downloaded cannot be recalled.')).toBeVisible();
    await page.getByRole('button', { name: 'Revoke link' }).last().click();
    await expect.poll(() => revoked).toBe(true);
    await expect(page.getByTestId('revoke-link')).toHaveCount(0);
  });

  test('flow 2: owner updates workshop document link defaults at 360x800 in Malayalam', async ({ page }) => {
    let savedPayload: Record<string, unknown> | null = null;
    await page.addInitScript((session) => {
      localStorage.setItem('sg.language', 'ml-IN');
      localStorage.setItem('garage.auth.session.local', JSON.stringify(session));
    }, OWNER_SESSION);

    await page.route('**/api/workshops/w1', (route) =>
      route.fulfill({
        json: {
          id: 'w1',
          name: 'Apex Motors',
          phone: '+91 98470 00001',
          address: '42 Ring Road',
          timeZone: 'Asia/Kolkata',
          documentLanguage: 'ml-IN',
          jobAgeingDays: 7,
          createdAt: '2026-12-01T00:00:00Z',
        },
      }),
    );
    await page.route('**/api/workshops/w1/members', (route) =>
      route.fulfill({
        json: [
          {
            memberId: 'm1',
            staffUserId: 'u1',
            displayName: 'Asha',
            email: 'asha@garage.in',
            phone: null,
            role: 'Owner',
            isActive: true,
            joinedAt: '2026-12-01T00:00:00Z',
          },
        ],
      }),
    );
    await page.route('**/api/workshops/w1/invitations', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/workshop/document-settings', async (route) => {
      if (route.request().method() === 'GET') {
        await route.fulfill({
          json: { linkDefaultDays: 30, deleteAfterDeliveryDefault: true, deleteAfterDeliveryDays: 7 },
        });
        return;
      }
      savedPayload = json(route);
      await route.fulfill({ json: savedPayload });
    });

    await page.goto('/app/staff');
    await page.locator('.garage-mobile-tab').last().click();
    await expect(page.getByTestId('doc-link-default-days')).toHaveValue('30');
    await expectNoHorizontalOverflow(page);

    await page.getByTestId('doc-link-default-days').fill('45');
    await page.getByTestId('doc-delete-after-delivery-days').fill('10');
    await page.getByTestId('save-doc-settings').click();

    await expect.poll(() => savedPayload).toEqual({
      linkDefaultDays: 45,
      deleteAfterDeliveryDefault: true,
      deleteAfterDeliveryDays: 10,
    });
    await expectNoHorizontalOverflow(page);
  });
});
