import { expect, test } from '@playwright/test';

test.describe('Stage 1 phone-width (360x800) flows', () => {
  test('owner signs up, verifies email, creates workshop, and lands on empty job book', async ({ page }) => {
    await page.route('**/api/auth/register', async (route) => {
      expect(route.request().headers()['ngsw-bypass']).toBe('true');
      await route.fulfill({ json: { message: 'Verification code sent.' } });
    });

    await page.route('**/api/auth/verify-email', async (route) => {
      await route.fulfill({
        json: {
          accessToken: 'jwt-owner-init',
          refreshToken: 'ref-owner-init',
          expiresAt: '2027-01-01T00:00:00Z',
          user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
          activeWorkshop: null,
          workshops: [],
        },
      });
    });

    await page.route('**/api/workshops', async (route) => {
      await route.fulfill({
        status: 201,
        json: {
          workshop: {
            id: 'w1',
            name: 'Apex Motors',
            phone: '+919876543210',
            address: '42 Ring Road',
            timeZone: 'Asia/Kolkata',
            documentLanguage: 'en-IN',
            createdAt: '2026-12-16T12:00:00Z',
          },
          session: {
            accessToken: 'jwt-owner-w1',
            refreshToken: 'ref-owner-w1',
            expiresAt: '2027-01-01T00:00:00Z',
            user: { id: 'u1', displayName: 'Asha', email: 'asha@garage.in', phone: null, emailVerified: true },
            activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
            workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' }],
          },
        },
      });
    });

    await page.goto('/sign-up');
    await page.locator('input[formcontrolname="displayName"]').fill('Asha');
    await page.locator('input[formcontrolname="email"]').fill('asha@garage.in');
    await page.locator('input[formcontrolname="password"]').fill('StrongPass123!');
    await page.getByRole('button', { name: 'Create account' }).click();

    await page.locator('input[formcontrolname="code"]').fill('123456');
    await page.getByRole('button', { name: 'Verify and continue' }).click();

    await expect(page).toHaveURL(/\/workshop-setup$/);
    await page.locator('input[formcontrolname="name"]').fill('Apex Motors');
    await page.locator('input[formcontrolname="phone"]').fill('+919876543210');
    await page.locator('textarea[formcontrolname="address"]').fill('42 Ring Road');
    await page.getByRole('button', { name: 'Create workshop' }).click();

    await expect(page).toHaveURL(/\/app\/jobs$/);
    await expect(page.getByText('Apex Motors')).toBeVisible();
    await expect(page.getByText('No open jobs yet')).toBeVisible();
  });

  test('shift change on a shared phone clears all previous staff data immediately', async ({ page }) => {
    let signInCount = 0;

    await page.route('**/api/auth/sign-in', async (route) => {
      signInCount++;
      if (signInCount === 1) {
        await route.fulfill({
          json: {
            accessToken: 'jwt-asha',
            refreshToken: 'ref-asha',
            expiresAt: '2027-01-01T00:00:00Z',
            user: { id: 'u1', displayName: 'Asha DayShift', email: 'asha@garage.in', phone: null, emailVerified: true },
            activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
            workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' }],
          },
        });
      } else {
        await route.fulfill({
          json: {
            accessToken: 'jwt-ravi',
            refreshToken: 'ref-ravi',
            expiresAt: '2027-01-01T00:00:00Z',
            user: { id: 'u2', displayName: 'Ravi EveningShift', email: 'ravi@garage.in', phone: null, emailVerified: true },
            activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Mechanic', memberId: 'm2' },
            workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Mechanic', memberId: 'm2' }],
          },
        });
      }
    });

    await page.route('**/api/auth/sign-out', async (route) => {
      await route.fulfill({ status: 204 });
    });

    await page.goto('/sign-in');
    await page.locator('input[formcontrolname="email"]').fill('asha@garage.in');
    await page.locator('input[formcontrolname="password"]').fill('StrongPass123!');
    await page.getByRole('button', { name: 'Sign in' }).click();

    await expect(page.getByText('Asha DayShift')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Staff' })).toBeVisible();

    // Asha signs out at shift change -> previous user's email must NOT remain pre-filled
    await page.getByTestId('sign-out-button').click();
    await expect(page).toHaveURL(/\/sign-in$/);
    await expect(page.getByText('Asha DayShift')).toHaveCount(0);
    await expect(page.locator('input[formcontrolname="email"]')).toHaveValue('');

    // Ravi signs in on the same shared phone as Mechanic
    await page.locator('input[formcontrolname="email"]').fill('ravi@garage.in');
    await page.locator('input[formcontrolname="password"]').fill('MechPass123!');
    await page.getByRole('button', { name: 'Sign in' }).click();

    await expect(page).toHaveURL(/\/app\/jobs$/);
    await expect(page.getByText('Ravi EveningShift')).toBeVisible();
    await expect(page.getByTestId('active-role-badge')).toContainText('Mechanic');
    await expect(page.getByRole('link', { name: 'Staff' })).toHaveCount(0);
    await expect(page.getByText('Asha DayShift')).toHaveCount(0);

    // Reloading the page keeps Ravi signed in instead of logging him out
    await page.reload();
    await expect(page).toHaveURL(/\/app\/jobs$/);
    await expect(page.getByText('Ravi EveningShift')).toBeVisible();
    await expect(page.getByTestId('active-role-badge')).toContainText('Mechanic');
  });
});
