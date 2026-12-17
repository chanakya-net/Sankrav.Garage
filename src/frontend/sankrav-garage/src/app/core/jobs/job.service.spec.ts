import { firstValueFrom } from 'rxjs';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { JobDetailDto } from '../api/jobs.contracts';
import { JobService, extractRevisionConflict, isRetryableFailure, newClientId } from './job.service';

function makeJobDetail(overrides: Partial<JobDetailDto> = {}): JobDetailDto {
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
    customerEmail: null,
    registrationNumber: 'KL07AB1234',
    makeModel: 'Swift',
    openedAt: '2026-12-15T04:30:00Z',
    updatedAt: '2026-12-15T04:30:00Z',
    expectedHandover: null,
    timeZone: 'Asia/Kolkata',
    intake: {
      odometerKm: 42000,
      fuelLevel: 4,
      complaint: 'Brake noise',
      requestedWork: null,
      belongings: null,
      existingDamage: null,
    },
    assignee: null,
    previousOdometerKm: 41000,
    notes: [],
    allowedStatuses: ['InProgress', 'Cancelled'],
    ...overrides,
  };
}

function setup(): { service: JobService; http: HttpTestingController } {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(JobService), http: TestBed.inject(HttpTestingController) };
}

describe('JobService requests', () => {
  let service: JobService;
  let http: HttpTestingController;

  beforeEach(() => ({ service, http } = setup()));

  afterEach(() => http.verify());

  it('lists the job book with status, assignment and search filters', async () => {
    const pending = firstValueFrom(service.list({ statuses: ['Open', 'InProgress'], assigned: 'me', search: ' KL07 ' }));
    const req = http.expectOne((r) => r.url === '/api/jobs');
    expect(req.request.params.get('status')).toBe('Open,InProgress');
    expect(req.request.params.get('assigned')).toBe('me');
    expect(req.request.params.get('search')).toBe('KL07');
    req.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 3, jobs: [] });
    expect((await pending).timeZone).toBe('Asia/Kolkata');

    const all = firstValueFrom(service.list());
    const allReq = http.expectOne((r) => r.url === '/api/jobs');
    expect(allReq.request.params.keys()).toEqual([]);
    allReq.flush({ timeZone: 'UTC', ageingAfterDays: 3, jobs: [] });
    await all;
  });

  it('opens, reads and changes a job with the expected revision', async () => {
    const opened = firstValueFrom(service.open({
      requestKey: 'k-1',
      customerId: 'c1',
      vehicleId: 'v1',
      intake: makeJobDetail().intake,
      expectedHandover: '2026-12-20',
    }));
    const openReq = http.expectOne('/api/jobs');
    expect(openReq.request.method).toBe('POST');
    expect(openReq.request.body.requestKey).toBe('k-1');
    openReq.flush(makeJobDetail({ revision: 1 }), { status: 201, statusText: 'Created' });
    expect((await opened).revision).toBe(1);

    const got = firstValueFrom(service.get('j1'));
    http.expectOne('/api/jobs/j1').flush(makeJobDetail());
    expect((await got).jobNumber).toBe('1042');

    const intake = firstValueFrom(
      service.updateIntake('j1', { expectedRevision: 5, intake: makeJobDetail().intake, expectedHandover: null }),
    );
    const intakeReq = http.expectOne('/api/jobs/j1/intake');
    expect(intakeReq.request.method).toBe('PATCH');
    expect(intakeReq.request.body.expectedRevision).toBe(5);
    intakeReq.flush(makeJobDetail({ revision: 6 }));
    await intake;

    const status = firstValueFrom(
      service.changeStatus('j1', { expectedRevision: 6, status: 'InProgress', delayReason: 'WaitingForParts' }),
    );
    const statusReq = http.expectOne('/api/jobs/j1/status');
    expect(statusReq.request.method).toBe('POST');
    expect(statusReq.request.body).toEqual({ expectedRevision: 6, status: 'InProgress', delayReason: 'WaitingForParts' });
    statusReq.flush(makeJobDetail({ revision: 7 }));
    await status;

    const assign = firstValueFrom(service.changeAssignment('j1', { expectedRevision: 7, memberId: null }));
    const assignReq = http.expectOne('/api/jobs/j1/assignment');
    expect(assignReq.request.method).toBe('PUT');
    assignReq.flush(makeJobDetail({ revision: 8 }));
    await assign;
  });

});

describe('JobService notes, history and assignees', () => {
  let service: JobService;
  let http: HttpTestingController;

  beforeEach(() => ({ service, http } = setup()));

  afterEach(() => http.verify());

  it('adds notes, reads history and lists assignees', async () => {
    const note = firstValueFrom(service.addNote('j1', { noteId: 'n-1', body: 'Called customer' }));
    const noteReq = http.expectOne('/api/jobs/j1/notes');
    expect(noteReq.request.body).toEqual({ noteId: 'n-1', body: 'Called customer' });
    noteReq.flush({ id: 'n-1', body: 'Called customer', memberId: 'm1', authorName: 'Asha', createdAt: '2026-12-16T10:00:00Z' });
    expect((await note).id).toBe('n-1');

    const history = firstValueFrom(service.history('j1'));
    http.expectOne('/api/jobs/j1/history').flush([]);
    expect(await history).toEqual([]);

    const assignees = firstValueFrom(service.listAssignees());
    http.expectOne('/api/jobs/assignees').flush([{ memberId: 'm2', displayName: 'Ravi', role: 'Mechanic' }]);
    expect((await assignees)[0].memberId).toBe('m2');
  });

});

describe('JobService helpers', () => {
  it('reads the current job from a revision conflict and classifies retryable failures', () => {
    const current = makeJobDetail({ revision: 6 });
    const conflict = new HttpErrorResponse({ status: 409, error: { code: 'Job.RevisionConflict', current } });
    expect(extractRevisionConflict(conflict)?.revision).toBe(6);
    expect(extractRevisionConflict(new HttpErrorResponse({ status: 409, error: { code: 'Job.Closed' } }))).toBeNull();
    expect(extractRevisionConflict(new Error('x'))).toBeNull();

    expect(isRetryableFailure(new HttpErrorResponse({ status: 0 }))).toBe(true);
    expect(isRetryableFailure(new HttpErrorResponse({ status: 503 }))).toBe(true);
    expect(isRetryableFailure(new HttpErrorResponse({ status: 409 }))).toBe(false);
  });

  it('makes v4 UUIDs on the phone', () => {
    const id = newClientId();
    expect(id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(newClientId()).not.toBe(id);
  });
});
