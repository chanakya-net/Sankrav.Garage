// Shared fixtures for the job screen specs. Test-only: excluded from the app build.
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { TranslocoTestingModule } from '@jsverse/transloco';
import { IB_THEME_APP_ID } from '@sankrav.garage/ui';
import type { AuthSessionResponse } from '../../core/api/garage.contracts';
import type { CustomerDto, JobDetailDto } from '../../core/api/jobs.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { JobDetailComponent } from './detail/job-detail.component';
import { JobDetailStore } from './detail/job-detail.store';
import type { IntakeFormGroup } from './intake/intake-form';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

export const EN = {
  jobs: {
    status: { Open: 'Open', InProgress: 'In progress' },
    delay: { WaitingForParts: 'Waiting for parts' },
    ageing: 'Open {{ days }} days',
    openedAt: 'Opened {{ time }}',
  },
};

export const SESSION: AuthSessionResponse = {
  accessToken: 'jwt',
  refreshToken: 'ref',
  expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
  refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
  sessionId: 's1',
  user: { id: 'u1', displayName: 'Asha', email: 'a@g.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Owner', memberId: 'm1' },
  workshops: [],
};

export const CUSTOMER: CustomerDto = {
  id: 'c1',
  name: 'Ravi Kumar',
  phone: '+91 98470 12345',
  email: 'ravi@example.com',
  createdAt: '2026-12-01T00:00:00Z',
  vehicles: [{ id: 'v1', customerId: 'c1', registrationNumber: 'KL07AB1234', makeModel: 'Swift', lastOdometerKm: 42000 }],
};

export function job(overrides: Partial<JobDetailDto> = {}): JobDetailDto {
  return {
    id: 'j1',
    jobNumber: '1042',
    mode: 'Standalone',
    workStatus: 'Open',
    delayReason: 'None',
    revision: 5,
    customerId: 'c1',
    vehicleId: 'v1',
    customerName: 'Ravi Kumar',
    customerPhone: '+91 98470 12345',
    customerEmail: 'ravi@example.com',
    registrationNumber: 'KL07AB1234',
    makeModel: 'Swift',
    openedAt: '2026-12-15T04:30:00Z',
    updatedAt: '2026-12-15T04:30:00Z',
    expectedHandover: null,
    timeZone: 'Asia/Kolkata',
    intake: { odometerKm: 42000, fuelLevel: 4, complaint: 'Brake noise', requestedWork: null, belongings: null, existingDamage: null },
    assignee: null,
    previousOdometerKm: 41000,
    notes: [],
    allowedStatuses: ['InProgress', 'Cancelled'],
    ...overrides,
  };
}

export const tick = (): Promise<void> => new Promise((r) => setTimeout(r, 0));

export function setup(extraProviders: unknown[] = []): { http: HttpTestingController; router: Router } {
  localStorage.clear();
  sessionStorage.clear();
  TestBed.configureTestingModule({
    imports: [
      TranslocoTestingModule.forRoot({
        langs: { 'en-IN': EN },
        translocoConfig: { availableLangs: ['en-IN'], defaultLang: 'en-IN' },
      }),
    ],
    providers: [
      { provide: IB_THEME_APP_ID, useValue: 'garage' },
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      ...(extraProviders as never[]),
    ],
  });
  TestBed.inject(AuthService).applySession(SESSION);
  const router = TestBed.inject(Router);
  vi.spyOn(router, 'navigate').mockResolvedValue(true);
  return { http: TestBed.inject(HttpTestingController), router };
}

/**
 * For afterEach: fails the test when a request it started was neither answered nor expected, so a test cannot pass
 * while the code under test is still waiting on the network. A test that never set up HTTP has nothing to check.
 */
export function verifyNoPendingRequests(): void {
  const http = TestBed.inject(HttpTestingController, null);
  // The open job also asks which customer messages it may offer; job-messages.spec.ts checks those requests.
  http?.match((r) => r.method === 'GET' && r.url.endsWith('/messages'));
  http?.verify();
}

export type DetailStore = InstanceType<typeof JobDetailStore>;

/** Opens job j1 as the router would, and hands back the screen's store. */
export function openDetail(): {
  http: HttpTestingController;
  comp: { startEdit: () => void; saveIntake: () => void; editForm: IntakeFormGroup };
  store: DetailStore;
} {
  const { http } = setup();
  const fixture = TestBed.createComponent(JobDetailComponent);
  fixture.componentRef.setInput('id', 'j1');
  fixture.detectChanges();
  http.expectOne('/api/jobs/j1').flush(job());
  http.expectOne('/api/jobs/assignees').flush([{ memberId: 'm2', displayName: 'Manoj', role: 'Mechanic' }]);
  return {
    http,
    comp: fixture.componentInstance as never,
    store: fixture.debugElement.injector.get(JobDetailStore),
  };
}

