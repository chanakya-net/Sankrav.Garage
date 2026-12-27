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
  workStatus: 'InProgress',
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


const MECHANIC_SESSION = {
  ...OWNER_SESSION,
  accessToken: 'jwt-mech',
  user: { ...OWNER_SESSION.user, id: 'u2', displayName: 'Manu' },
  activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Mechanic', memberId: 'm2' },
  workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Mechanic', memberId: 'm2' }],
};

const ALL_ALLOWED = {
  canEditLines: true,
  canSeePrices: true,
  canSetPrices: true,
  canSendForApproval: true,
  canRecordApproval: true,
  canCompleteAndDeliver: true,
  canEditCustomer: true,
};

const NO_HANDOVER = {
  completedAt: null,
  deliveredAt: null,
  externalBillNumber: null,
  differenceReason: null,
  latestCompletionDocumentId: null,
  latestCompletionVersion: null,
  completionTotalPaise: null,
};

function work(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    jobId: 'j1',
    jobNumber: '1042',
    revision: 2,
    workStatus: 'InProgress',
    approvalState: 'None',
    timeZone: 'Asia/Kolkata',
    permissions: ALL_ALLOWED,
    customerHasEmail: true,
    customerGetsWhatsApp: false,
    customerPhoneUsable: true,
    plannedTotalPaise: 0,
    approvedTotalPaise: 0,
    actualTotalPaise: 0,
    lines: [],
    estimates: [],
    openRequest: null,
    requests: [],
    approvals: [],
    handover: NO_HANDOVER,
    ...overrides,
  };
}

const PADS = {
  id: 'l1',
  kind: 'Part',
  description: 'Front brake pads',
  reasonNeeded: 'Worn to 2 mm',
  impactIfNotDone: 'Longer stopping distance',
  unit: 'set',
  plannedQuantity: '1',
  unitPricePaise: 180_000,
  plannedTotalPaise: 180_000,
  isPriced: true,
  usedQuantity: '0',
  status: 'NeedsApproval',
  need: 'NewLine',
  attention: 'None',
  decision: null,
  proposedBy: 'm1',
  proposedByName: 'Asha',
  favouriteId: null,
  entries: [],
  updatedAt: '2026-12-16T05:00:00Z',
};

const ESTIMATE = {
  documentId: 'est-1',
  version: 1,
  totalPaise: 180_000,
  needsApprovalPaise: 180_000,
  needsApprovalCount: 1,
  decision: null,
  createdAt: '2026-12-16T05:01:00Z',
  createdByName: 'Asha',
  approvalLineIds: ['l1'],
};

function json(route: Route): Record<string, unknown> {
  return route.request().postDataJSON() as Record<string, unknown>;
}

async function expectNoHorizontalOverflow(page: Page): Promise<void> {
  const width = await page.evaluate(() => document.scrollingElement?.scrollWidth ?? 0);
  expect(width).toBeLessThanOrEqual(360);
}

async function signIn(page: Page, session: unknown): Promise<void> {
  await page.addInitScript((s) => {
    localStorage.setItem('sg.language', 'en-IN');
    localStorage.setItem('garage.auth.session.local', JSON.stringify(s));
  }, session);
  await page.route('**/api/jobs/j1', (route) => route.fulfill({ json: JOB }));
  await page.route('**/api/jobs/assignees', (route) => route.fulfill({ json: [] }));
  await page.route('**/api/favourites', (route) => route.fulfill({ json: [] }));
}

test.describe('Stage 5 estimates, approval and handover at 360x800', () => {
  test('job pencil opens the live contact and refreshes approval eligibility after saving', async ({ page }) => {
    await signIn(page, OWNER_SESSION);
    let email: string | null = null;
    let updates = 0;
    const contact = { id: JOB.customerId, name: 'Current name', phone: '9876543210', vehicles: [] };
    await page.route('**/api/customers/c1', async (route) => {
      if (route.request().method() === 'PATCH') {
        updates++;
        expect(json(route)).toEqual({
          name: contact.name, phone: contact.phone, email: 'customer@example.test', messagesAllowed: true,
        });
        email = 'customer@example.test';
      }
      await route.fulfill({ json: { ...contact, email } });
    });
    await page.route('**/api/jobs/j1/work', (route) => route.fulfill({
      json: work({ customerHasEmail: !!email, lines: [PADS], estimates: [ESTIMATE], approvalState: 'WaitingForApproval' }),
    }));
    await page.goto('/app/jobs/j1');
    await page.getByRole('button', { name: 'Work', exact: true }).click();
    await expect(page.getByTestId('send-blocked-reason')).toBeVisible();
    await page.getByRole('button', { name: 'Edit customer' }).click();
    await expect(page.getByTestId('edit-customer-name')).toHaveValue(contact.name);
    await expect(page.getByTestId('edit-customer-phone')).toHaveValue(contact.phone);
    await expect(page.getByRole('switch', { name: /WhatsApp messages about their vehicle from Apex Motors/ })).toBeChecked();
    await page.getByTestId('edit-customer-email').fill('customer@example.test');
    await page.getByTestId('save-customer-edit').click();
    await expect(page.getByTestId('customer-edit')).toHaveCount(0);
    await expect(page.getByTestId('send-approval')).toBeVisible();
    await expect(page.getByTestId('job-customer')).toHaveText(JOB.customerName);
    await expectNoHorizontalOverflow(page);
    expect(updates).toBe(1);
  });

  test('flow 1: adviser adds a priced line, makes an estimate and emails the approval link without seeing it', async ({ page }) => {
    let current = work();
    let estimateKey: unknown = null;
    await signIn(page, OWNER_SESSION);
    await page.route('**/api/alerts', (route) =>
      route.fulfill({
        json: {
          unreadCount: 1,
          alerts: [
            {
              id: 'al1',
              jobId: 'j1',
              jobNumber: '1042',
              registration: 'KL07EF9012',
              kind: 'ApprovalAnswered',
              approvedCount: 1,
              declinedCount: 0,
              customerComment: null,
              estimateVersion: 1,
              createdAt: '2026-12-16T05:30:00Z',
              readAt: null,
            },
          ],
        },
      }),
    );
    await page.route('**/api/jobs/j1/work', (route) => route.fulfill({ json: current }));
    await page.route('**/api/jobs/j1/lines', async (route) => {
      const body = json(route);
      expect(body['expectedRevision']).toBe(2);
      expect(body['quantity']).toBe('1');
      expect(body['unitPricePaise']).toBe(180_000);
      current = work({ revision: 3, lines: [PADS], plannedTotalPaise: 180_000 });
      await route.fulfill({ json: current });
    });
    await page.route('**/api/jobs/j1/estimates', async (route) => {
      estimateKey = json(route)['requestKey'];
      current = { ...current, revision: 4, estimates: [ESTIMATE] };
      await route.fulfill({ status: 201, json: { document: { id: 'est-1' }, replayed: false, work: current } });
    });
    await page.route('**/api/estimates/est-1/approval-requests', async (route) => {
      current = {
        ...current,
        approvalState: 'WaitingForApproval',
        openRequest: {
          id: 'ar1',
          documentId: 'est-1',
          estimateVersion: 1,
          status: 'Sent',
          recipientEmailMasked: 'r•••@g•••.com',
          emailStatus: 'Sent',
          sentAt: '2026-12-16T05:02:00Z',
          expiresAt: '2026-12-23T05:02:00Z',
          firstOpenedAt: null,
          failedIdentityChecks: 0,
          sentBy: 'm1',
          sentByName: 'Asha',
          senderChangedContact: false,
          canResend: true,
          canCancel: true,
        },
      };
      await route.fulfill({ json: current });
    });

    await page.goto('/app/jobs/j1');
    await expect(page.getByTestId('alerts-count')).toHaveText('1');
    await page.getByRole('button', { name: 'Work', exact: true }).click();
    await expect(page.getByTestId('no-lines')).toBeVisible();

    await page.getByTestId('add-line').click();
    await page.getByTestId('line-description').fill('Front brake pads');
    await page.getByTestId('line-unit').fill('set');
    await page.getByTestId('line-price').fill('1800');
    await page.getByTestId('line-reason').fill('Worn to 2 mm');
    await page.getByTestId('line-impact').fill('Longer stopping distance');
    await page.getByTestId('save-line').click();
    await expect(page.getByTestId('line-title')).toHaveText('Front brake pads');
    await expect(page.getByTestId('planned-total')).toHaveText('₹1,800');

    await page.getByTestId('create-estimate').click();
    await expect(page.getByTestId('answerable-estimate')).toContainText('Estimate v1: 1 items need approval');
    expect(typeof estimateKey).toBe('string');

    await page.getByTestId('send-approval').click();
    await expect(page.getByTestId('open-request')).toContainText('r•••@g•••.com');
    await expect(page.getByTestId('approval-state')).toBeVisible();
    // The link is emailed by the server; it never appears on the staff screen.
    await expect(page.locator('body')).not.toContainText('/a/');
    await expectNoHorizontalOverflow(page);
  });

  test('flow 2: a mechanic with prices hidden sees no amounts and records what was used', async ({ page }) => {
    // The server gives a mechanic with prices hidden no right to send or resend an approval link.
    const hidden = {
      ...ALL_ALLOWED,
      canSeePrices: false,
      canSetPrices: false,
      canSendForApproval: false,
      canRecordApproval: false,
      canCompleteAndDeliver: false,
    };
    const covered = { ...PADS, unitPricePaise: null, plannedTotalPaise: null, status: 'Covered', need: 'None' };
    let current = work({ permissions: hidden, plannedTotalPaise: null, approvedTotalPaise: null, actualTotalPaise: null, lines: [covered] });
    await signIn(page, MECHANIC_SESSION);
    await page.route('**/api/alerts', (route) => route.fulfill({ json: { unreadCount: 0, alerts: [] } }));
    await page.route('**/api/jobs/j1/work', (route) => route.fulfill({ json: current }));
    await page.route('**/api/jobs/j1/lines/l1/entries', async (route) => {
      const body = json(route);
      expect(body['quantity']).toBe('1');
      expect(body['kind']).toBe('Used');
      current = { ...current, revision: 3, lines: [{ ...covered, usedQuantity: '1' }] };
      await route.fulfill({ json: current });
    });

    await page.goto('/app/jobs/j1');
    await page.getByRole('button', { name: 'Work', exact: true }).click();
    await expect(page.getByTestId('prices-hidden-banner')).toBeVisible();
    await expect(page.getByTestId('job-edit-customer')).toHaveCount(0);
    await expect(page.getByTestId('job-work')).not.toContainText('₹');
    await expect(page.getByTestId('send-approval')).toHaveCount(0);
    await expect(page.getByTestId('resend-approval')).toHaveCount(0);
    await expect(page.getByTestId('create-estimate')).toHaveCount(0);

    await page.getByTestId('record-used').click();
    await page.getByTestId('used-quantity').fill('1');
    await page.getByTestId('save-used').click();
    await expect(page.getByTestId('work-line')).toContainText('Used: 1 set');
    await expectNoHorizontalOverflow(page);
  });

  test('flow 3: an adviser records the customer phone answer, completes the job and hands it over', async ({ page }) => {
    const covered = { ...PADS, status: 'Covered', need: 'None', usedQuantity: '1' };
    const answered = {
      ...ESTIMATE,
      decision: 'Approved',
    };
    let current = work({
      revision: 4,
      approvalState: 'WaitingForApproval',
      plannedTotalPaise: 180_000,
      lines: [{ ...PADS, usedQuantity: '1' }],
      estimates: [ESTIMATE],
    });
    let completionKey: unknown = null;
    await signIn(page, OWNER_SESSION);
    await page.route('**/api/alerts', (route) => route.fulfill({ json: { unreadCount: 0, alerts: [] } }));
    await page.route('**/api/jobs/j1/work', (route) => route.fulfill({ json: current }));
    await page.route('**/api/estimates/est-1/approval', async (route) => {
      const body = json(route);
      expect(body['approvedByName']).toBe('Ravi Kumar');
      expect(body['method']).toBe('Phone');
      expect(body['items']).toEqual([{ jobLineId: 'l1', decision: 'Approved', note: null }]);
      current = {
        ...current,
        revision: 5,
        approvalState: 'None',
        approvedTotalPaise: 180_000,
        actualTotalPaise: 180_000,
        lines: [covered],
        estimates: [answered],
        approvals: [
          {
            id: 'ap1',
            documentId: 'est-1',
            estimateVersion: 1,
            decision: 'Approved',
            method: 'Phone',
            approvedByName: 'Ravi Kumar',
            customerComment: null,
            evidenceNote: null,
            recipientEmailMasked: null,
            concern: 'None',
            recordedByName: 'Asha',
            at: '2026-12-16T05:20:00Z',
            lines: [{ jobLineId: 'l1', description: 'Front brake pads', decision: 'Approved', quantity: '1', unitPricePaise: 180_000, customerNote: null }],
          },
        ],
      };
      await route.fulfill({ json: current });
    });
    await page.route('**/api/jobs/j1/completion', async (route) => {
      const body = json(route);
      completionKey = body['requestKey'];
      expect(body['expectedRevision']).toBe(5);
      expect(body['differenceReason']).toBeNull();
      expect(body['externalBillNumber']).toBe('INV-77');
      current = {
        ...current,
        revision: 6,
        workStatus: 'WorkComplete',
        handover: {
          ...NO_HANDOVER,
          completedAt: '2026-12-16T06:00:00Z',
          externalBillNumber: 'INV-77',
          latestCompletionDocumentId: 'cmp-1',
          latestCompletionVersion: 1,
          completionTotalPaise: 180_000,
        },
      };
      await route.fulfill({ status: 201, json: { document: { id: 'cmp-1' }, replayed: false, work: current } });
    });
    await page.route('**/api/jobs/j1/delivery', async (route) => {
      const body = json(route);
      expect(body['expectedRevision']).toBe(6);
      expect(body['externalBillNumber']).toBe('INV-77');
      current = {
        ...current,
        revision: 7,
        workStatus: 'Delivered',
        handover: { ...(current['handover'] as object), deliveredAt: '2026-12-16T06:10:00Z', externalBillNumber: 'INV-77' },
      };
      await route.fulfill({ json: current });
    });

    await page.goto('/app/jobs/j1');
    await page.getByRole('button', { name: 'Work', exact: true }).click();
    await expect(page.getByTestId('answerable-estimate')).toBeVisible();
    await expect(page.getByTestId('complete-job')).toHaveCount(0);

    await page.getByTestId('record-approval').click();
    await page.getByTestId('approved-by').fill('Ravi Kumar');
    await page.getByTestId('approve-line').click();
    await page.getByTestId('save-approval').click();
    await expect(page.getByTestId('approval-row')).toContainText('Ravi Kumar');
    await expect(page.getByTestId('line-status')).toHaveText('Approved');
    await expect(page.getByTestId('answerable-estimate')).toHaveCount(0);

    await page.getByTestId('bill-number').fill('INV-77');
    await page.getByTestId('complete-job').click();
    await expect(page.getByTestId('completion-note')).toContainText('Completion summary v1 saved');
    expect(typeof completionKey).toBe('string');

    await expect(page.getByTestId('completion-note')).toContainText('INV-77');
    await expect(page.getByTestId('bill-number')).toHaveCount(0);
    await expect(page.getByTestId('complete-job')).toHaveCount(0);
    await expect(page.getByTestId('record-used')).toHaveCount(0);
    await expect(page.getByTestId('job-edit-customer')).toHaveCount(0);
    await page.getByTestId('deliver-job').click();
    await expect(page.getByTestId('delivered-note')).toContainText('Delivered. This job is closed.');
    await expect(page.getByTestId('delivered-note')).toContainText('INV-77');
    await expectNoHorizontalOverflow(page);
  });

  test('completed jobs keep notes, photos and receipts read-only until a manager or owner reopens', async ({ page }) => {
    await signIn(page, OWNER_SESSION);
    await page.route('**/api/alerts', (route) => route.fulfill({ json: { unreadCount: 0, alerts: [] } }));
    await page.route('**/api/jobs/j1', (route) =>
      route.fulfill({ json: { ...JOB, workStatus: 'WorkComplete', allowedStatuses: ['InProgress'] } }),
    );
    await page.route('**/api/jobs/j1/photos', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/jobs/j1/documents', (route) => route.fulfill({
      json: { jobId: 'j1', defaultLanguage: 'en-IN', versions: [], linkDefaults: {} },
    }));
    await page.route('**/api/jobs/j1/status', (route) => {
      expect(json(route)).toEqual({ expectedRevision: 2, status: 'InProgress' });
      return route.fulfill({ json: { ...JOB, revision: 3 } });
    });

    await page.goto('/app/jobs/j1?photos=intake');
    await expect(page.getByTestId('job-photos')).toBeVisible();
    await expect(page.getByTestId('photo-folders')).toBeVisible();
    for (const action of ['photo-guide', 'photo-take', 'photo-gallery', 'job-edit-customer', 'move-Cancelled']) {
      await expect(page.getByTestId(action)).toHaveCount(0);
    }
    await page.getByRole('button', { name: 'Documents', exact: true }).click();
    await expect(page.getByTestId('job-documents')).toBeVisible();
    await expect(page.getByTestId('create-receipt-card')).toHaveCount(0);
    await page.getByRole('button', { name: 'Notes', exact: true }).click();
    await expect(page.getByTestId('add-note')).toHaveCount(0);
    await page.getByTestId('move-InProgress').click();
    await expect(page.getByTestId('add-note')).toBeVisible();
    await expect(page.getByTestId('job-edit-customer')).toBeVisible();
    await expectNoHorizontalOverflow(page);
  });
});
