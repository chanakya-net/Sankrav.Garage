import type { HttpTestingController } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { patchState } from '@ngrx/signals';
import { unprotected } from '@ngrx/signals/testing';
import type { CustomerDto, JobSummaryDto } from '../../core/api/jobs.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { EMPTY_INTAKE_FORM, loadIntakeDraft, saveIntakeDraft } from '../../core/jobs/intake-draft.storage';
import { JobConflictDialogComponent } from './detail/job-conflict-dialog.component';
import { photoItem } from '../../core/outbox/outbox.testing';
import { indexedDbOutbox } from '../../core/outbox/outbox.store';
import { PhotoProcessor } from '../../core/photos/photo-processor.service';
import { JobDetailComponent } from './detail/job-detail.component';
import { JobDetailStore } from './detail/job-detail.store';
import { JobNotesComponent } from './detail/job-notes.component';
import { CustomerEditComponent } from './intake/customer-edit.component';
import { CustomerEditStore } from './intake/customer-edit.store';
import { CustomerPickerComponent, type PickedCustomerVehicle } from './intake/customer-picker.component';
import { CustomerPickerStore } from './intake/customer-picker.store';
import { JobIntakeComponent } from './intake/job-intake.component';
import { JobIntakeStore } from './intake/job-intake.store';
import { JobBookComponent } from './job-book.component';
import { JobBookStore } from './job-book.store';
import {
  CUSTOMER,
  SESSION,
  job,
  openDetail,
  setup,
  tick,
} from './jobs.testing';
import { OutboxService } from '../../core/outbox/outbox.service';

describe('JobBookComponent', () => {
  it('shows status, delay reason next to it, ageing badge and workshop-zone time', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(JobBookComponent);
    fixture.detectChanges();
    const row: JobSummaryDto = {
      ...job(),
      workStatus: 'InProgress',
      delayReason: 'WaitingForParts',
      isAgeing: true,
      daysOpen: 9,
      assignee: { memberId: 'm2', displayName: 'Manoj', role: 'Mechanic' },
    };
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [row] });
    await tick();
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('#1042');
    expect(text).toContain('In progress');
    expect(text).toContain('Waiting for parts');
    expect(text).toContain('Open 9 days');
    expect(text).toContain('Manoj');
    expect(text).toContain('10:00');

    const comp = fixture.componentInstance as unknown as { toggleAssignedToMe: () => void; onStatusFilter: (v: string) => void };
    comp.toggleAssignedToMe();
    const mine = http.expectOne((r) => r.url === '/api/jobs');
    expect(mine.request.params.get('assigned')).toBe('me');
    mine.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    comp.onStatusFilter('all');
    const all = http.expectOne((r) => r.url === '/api/jobs');
    expect(all.request.params.has('status')).toBe(false);
    all.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    await tick();
    http.verify();
  });

  it('says when it is showing only my jobs, keeps that in the address bar, and shows all again', async () => {
    const { http, router } = setup();
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    const lastQuery = (): Record<string, unknown> =>
      (navigate.mock.calls.at(-1)?.[1]?.queryParams ?? {}) as Record<string, unknown>;
    const fixture = TestBed.createComponent(JobBookComponent);
    fixture.detectChanges();
    const unassigned: JobSummaryDto = { ...job(), isAgeing: false, daysOpen: 0 };
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [unassigned] });
    await tick();

    const button = (id: string): HTMLButtonElement =>
      fixture.nativeElement.querySelector(`[data-testid="${id}"]`) as HTMLButtonElement;
    button('assigned-to-me').click();
    const mine = http.expectOne((r) => r.url === '/api/jobs');
    expect(mine.request.params.get('assigned')).toBe('me');
    mine.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    await tick();
    fixture.detectChanges();
    expect(lastQuery()['mine']).toBe('1');
    expect(button('assigned-to-me').getAttribute('aria-pressed')).toBe('true');
    expect(fixture.nativeElement.querySelector('[data-testid="mine-only-notice"]')).not.toBeNull();

    button('clear-job-filters').click();
    const all = http.expectOne((r) => r.url === '/api/jobs');
    expect(all.request.params.has('assigned')).toBe(false);
    all.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [unassigned] });
    await tick();
    fixture.detectChanges();
    expect(lastQuery()['mine']).toBeNull();
    expect(fixture.nativeElement.querySelector('[data-testid="mine-only-notice"]')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('#1042');
    http.verify();
  });
});

describe('JobBookStore', () => {
  it('drops the previous workshop\'s search and filters when the workshop changes', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(JobBookComponent);
    fixture.detectChanges();
    const store = fixture.debugElement.injector.get(JobBookStore);
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });

    store.applyFilters({ assignedToMe: true, statusFilter: 'all', search: 'KL07' });
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });

    TestBed.inject(AuthService).applySession({
      ...SESSION,
      activeWorkshop: { workshopId: 'w2', name: 'Second', role: 'Owner', memberId: 'm9' },
    });
    fixture.detectChanges();
    const fresh = http.expectOne((r) => r.url === '/api/jobs');
    expect(fresh.request.params.has('assigned')).toBe(false);
    expect(fresh.request.params.has('search')).toBe(false);
    expect(fresh.request.params.get('status')).not.toBeNull();
    fresh.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    expect(store.isFiltered()).toBe(false);
    http.verify();
  });

  it('searches the same word again after the filters were cleared', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(JobBookComponent);
    fixture.detectChanges();
    const store = fixture.debugElement.injector.get(JobBookStore);
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    const pause = (): Promise<void> => new Promise((r) => setTimeout(r, 250));

    store.searchTyped('swift');
    await pause();
    expect(http.expectOne((r) => r.url === '/api/jobs').request.params.get('search')).toBe('swift');

    store.applyFilters({ search: '' });
    http.expectOne((r) => r.url === '/api/jobs').flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });

    store.searchTyped('swift');
    await pause();
    expect(http.expectOne((r) => r.url === '/api/jobs').request.params.get('search')).toBe('swift');
  });
});

describe('CustomerPickerComponent', () => {
  it('shows shared-phone matches before creating, never merges, then adds the vehicle', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(CustomerPickerComponent);
    const picked: PickedCustomerVehicle[] = [];
    fixture.componentInstance.picked.subscribe((p) => picked.push(p));
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      customerForm: { patchValue: (v: { name: string; phone: string; email: string }) => void };
      vehicleForm: { setValue: (v: { registrationNumber: string; makeModel: string }) => void };
      submitCustomer: () => Promise<void>;
      createAnyway: () => Promise<void>;
      submitVehicle: () => Promise<void>;
    };
    const store = fixture.debugElement.injector.get(CustomerPickerStore);

    comp.customerForm.patchValue({ name: 'Meera Kumar', phone: '98470 12345', email: 'meera@example.com' });
    const submitted = comp.submitCustomer();
    const search = http.expectOne((r) => r.url === '/api/customers' && r.method === 'GET');
    expect(search.request.params.get('search')).toBe('9847012345');
    search.flush([CUSTOMER]);
    await submitted;
    expect(store.mode()).toBe('phoneMatches');
    http.expectNone((r) => r.method === 'POST');

    const created = comp.createAnyway();
    const post = http.expectOne((r) => r.url === '/api/customers' && r.method === 'POST');
    expect(post.request.body).toEqual({
      name: 'Meera Kumar', phone: '98470 12345', email: 'meera@example.com', messagesAllowed: true,
    });
    post.flush({ ...CUSTOMER, id: 'c2', name: 'Meera Kumar', vehicles: [] });
    await created;
    expect(store.mode()).toBe('newVehicle');

    comp.vehicleForm.setValue({ registrationNumber: ' KL07CD5678 ', makeModel: '' });
    const vehicle = comp.submitVehicle();
    const vReq = http.expectOne('/api/vehicles');
    expect(vReq.request.body).toEqual({ customerId: 'c2', registrationNumber: 'KL07CD5678', makeModel: null });
    vReq.flush({ id: 'v2', customerId: 'c2', registrationNumber: 'KL07CD5678', makeModel: null, lastOdometerKm: null });
    await vehicle;
    expect(picked[0].customer.id).toBe('c2');
    expect(picked[0].vehicle.id).toBe('v2');
    http.verify();
  });
});

describe('JobIntakeComponent', () => {
  it('keeps the draft and form together if Start over is blocked', () => {
    setup();
    const fixture = TestBed.createComponent(JobIntakeComponent);
    const store = fixture.debugElement.injector.get(JobIntakeStore);
    const component = fixture.componentInstance as unknown as {
      startOver(): void;
      form: { controls: { complaint: { setValue(value: string): void; value: string } } };
    };
    const complaint = component.form.controls.complaint;
    complaint.setValue('Brake noise');
    patchState(unprotected(store), { submitting: true });
    component.startOver();
    expect(complaint.value).toBe('Brake noise');
    expect(store.form().complaint).toBe('Brake noise');
    patchState(unprotected(store), { submitting: false });
    component.startOver();
    expect(complaint.value).toBe('');
    expect(store.form().complaint).toBe('');
  });

  it('reports a device storage failure for a processed draft photo', async () => {
    const blob = { arrayBuffer: async () => new ArrayBuffer(2) };
    const capture = async () => ({ ...photoItem('p1'), photo: blob, preview: blob });
    setup([{ provide: PhotoProcessor, useValue: { capture } }]);
    const add = vi.spyOn(indexedDbOutbox, 'add').mockRejectedValueOnce(new DOMException('full', 'QuotaExceededError'));
    try {
      const outbox = TestBed.inject(OutboxService);
      expect(await outbox.addPhoto('intake:key', 'Outside', new Blob())).toBe('storage');
      expect(outbox.preparingFor('intake:key')).toEqual([]);
    } finally {
      add.mockRestore();
    }
  });

  it('sends the receipt by itself after the last upload fails, and lets staff try again when that fails', () => {
    const { http, router } = setup();
    const fixture = TestBed.createComponent(JobDetailComponent);
    const items = signal([photoItem('p1')]);
    vi.spyOn(TestBed.inject(OutboxService), 'forJob').mockImplementation(() => items());
    fixture.componentRef.setInput('id', 'j1');
    fixture.componentRef.setInput('share', 'intake');
    fixture.detectChanges();
    http.expectOne('/api/jobs/j1').flush(job());
    http.expectOne('/api/jobs/assignees').flush([]);
    fixture.detectChanges();
    http.expectNone('/api/jobs/j1/documents');
    items.set([photoItem('p1', { state: 'failed' })]);
    fixture.detectChanges();
    http.expectOne('/api/jobs/j1/documents').flush({ versions: [], defaultLanguage: 'en-IN' });
    http.expectOne('/api/jobs/j1/photos').flush([]);
    fixture.detectChanges();
    http.expectOne({ method: 'POST', url: '/api/jobs/j1/documents' }).flush(null, { status: 500, statusText: 'Error' });
    fixture.detectChanges();
    // Tried once only: the button is for staff.
    http.expectNone({ method: 'POST', url: '/api/jobs/j1/documents' });
    expect(fixture.nativeElement.querySelector('[data-testid="share-intake"]')).not.toBeNull();
    const component = fixture.componentInstance as unknown as { selectTab(tab: 'intake'): void };
    component.selectTab('intake');
    expect(router.navigate).toHaveBeenCalledWith([], { queryParams: { share: null }, queryParamsHandling: 'merge', replaceUrl: true });
    http.verify();
  });
});

describe('JobIntakeComponent recovery', () => {
  it('restores the draft and reuses one request key when the reply is lost', async () => {
    const { http, router } = setup();
    saveIntakeDraft('u1', 'w1', {
      customer: CUSTOMER,
      vehicle: CUSTOMER.vehicles[0],
      form: { ...EMPTY_INTAKE_FORM, odometerKm: '43000', complaint: 'Brake noise', fuelLevel: 2 },
      requestKey: null,
      savedAt: '2026-12-16T10:00:00Z',
    });
    const fixture = TestBed.createComponent(JobIntakeComponent);
    fixture.detectChanges();
    const store = fixture.debugElement.injector.get(JobIntakeStore);
    expect(store.draftRestored()).toBe(true);

    store.openJob();
    http.expectNone('/api/jobs');
    store.next();
    store.next();
    store.setEstimate('12.555');
    store.openJob();
    http.expectNone('/api/jobs');
    store.setEstimate('1234.50');
    store.openJob();
    const lost = http.expectOne('/api/jobs');
    const key = lost.request.body.requestKey as string;
    expect(key).toBeTruthy();
    expect(lost.request.body.intake).toEqual({
      roughEstimatePaise: 123450,
      odometerKm: 43000,
      fuelLevel: 2,
      complaint: 'Brake noise',
      requestedWork: null,
      belongings: null,
      existingDamage: null,
    });
    lost.error(new ProgressEvent('error'));
    expect(store.lostReply()).toBe(true);
    expect(loadIntakeDraft('u1', 'w1')?.requestKey).toBe(key);

    store.openJob();
    const replay = http.expectOne('/api/jobs');
    expect(replay.request.body.requestKey).toBe(key);
    replay.flush(job({ revision: 1 }), { status: 200, statusText: 'OK' });
    await vi.waitFor(() => expect(loadIntakeDraft('u1', 'w1')).toBeNull());
    expect(router.navigate).toHaveBeenCalledWith(['/app/jobs', 'j1'], { replaceUrl: true, queryParams: { share: 'intake' } });
    http.verify();
  });
});

describe('JobDetailComponent', () => {
  it('shows both versions on a revision conflict and re-applies with the current revision', async () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();
    comp.editForm.controls.complaint.setValue('Brake noise and pulling left');

    comp.saveIntake();
    const stale = http.expectOne('/api/jobs/j1/intake');
    expect(stale.request.body.expectedRevision).toBe(5);
    const theirs = job({ revision: 6, expectedHandover: '2026-12-20' });
    stale.flush(
      { status: 409, code: 'Job.RevisionConflict', title: 'Conflict', current: theirs },
      { status: 409, statusText: 'Conflict' },
    );
    const conflict = store.conflict();
    expect(conflict?.mine.intake.complaint).toBe('Brake noise and pulling left');
    expect(conflict?.theirs.expectedHandover).toBe('2026-12-20');

    store.applyMine();
    const resend = http.expectOne('/api/jobs/j1/intake');
    expect(resend.request.body.expectedRevision).toBe(6);
    expect(resend.request.body.intake.complaint).toBe('Brake noise and pulling left');
    resend.flush(job({ revision: 7, intake: { ...theirs.intake, complaint: 'Brake noise and pulling left' } }));
    expect(store.job()?.revision).toBe(7);
    expect(store.editing()).toBe(false);
    http.verify();
  });

  it('keeps the server version when the person chooses theirs, and moves status without touching the delay', async () => {
    const { http, store } = openDetail();
    store.submit({ kind: 'status', status: 'InProgress' });
    const req = http.expectOne('/api/jobs/j1/status');
    expect(req.request.body).toEqual({ expectedRevision: 5, status: 'InProgress' });
    const theirs = job({ revision: 6, delayReason: 'WaitingForParts' });
    req.flush({ code: 'Job.RevisionConflict', current: theirs }, { status: 409, statusText: 'Conflict' });
    store.keepTheirs();
    expect(store.job()?.delayReason).toBe('WaitingForParts');
    expect(store.conflict()).toBeNull();
    http.verify();
  });
});

describe('JobDetailComponent conflicts after someone else saved', () => {
  it('re-applies a delay reason with the status the other person moved the job to', async () => {
    const { http, store } = openDetail();
    store.submit({ kind: 'delay', delayReason: 'WaitingForParts' });
    const stale = http.expectOne('/api/jobs/j1/status');
    expect(stale.request.body).toEqual({ expectedRevision: 5, status: 'Open', delayReason: 'WaitingForParts' });
    const theirs = job({ revision: 6, workStatus: 'InProgress', allowedStatuses: ['WorkComplete'] });
    stale.flush({ code: 'Job.RevisionConflict', current: theirs }, { status: 409, statusText: 'Conflict' });

    // Resending "Open" would try to move the job back; the delay goes with the newer status instead.
    store.applyMine();
    const resend = http.expectOne('/api/jobs/j1/status');
    expect(resend.request.body).toEqual({ expectedRevision: 6, status: 'InProgress', delayReason: 'WaitingForParts' });
    resend.flush(job({ revision: 7, workStatus: 'InProgress', delayReason: 'WaitingForParts' }));
    expect(store.job()?.delayReason).toBe('WaitingForParts');
    http.verify();
  });

  it('does not re-apply an intake edit to a job someone closed meanwhile', async () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();
    comp.saveIntake();
    const theirs = job({ revision: 6, workStatus: 'Cancelled', allowedStatuses: [] });
    http
      .expectOne('/api/jobs/j1/intake')
      .flush({ code: 'Job.RevisionConflict', current: theirs }, { status: 409, statusText: 'Conflict' });

    const dialog = TestBed.createComponent(JobConflictDialogComponent);
    dialog.componentRef.setInput('theirs', theirs);
    expect((dialog.componentInstance as unknown as { canApplyMine: () => boolean }).canApplyMine()).toBe(false);

    store.applyMine();
    http.expectNone('/api/jobs/j1/intake');
    expect(store.editing()).toBe(false);
    expect(store.job()?.workStatus).toBe('Cancelled');
    http.verify();
  });
});

describe('CustomerEditComponent', () => {
  function openEdit(): {
    http: HttpTestingController;
    comp: {
      form: { patchValue: (v: { name: string; phone: string; email: string }) => void };
      save: () => Promise<void>;
      onQuery: (e: Event) => void;
      moveTo: (c: CustomerDto) => Promise<void>;
    };
    store: InstanceType<typeof CustomerEditStore>;
    events: string[];
  } {
    const { http } = setup();
    const fixture = TestBed.createComponent(CustomerEditComponent);
    fixture.componentRef.setInput('customer', CUSTOMER);
    const events: string[] = [];
    fixture.componentInstance.saved.subscribe((c) => events.push('saved:' + c.name));
    fixture.componentInstance.moved.subscribe(() => events.push('moved'));
    fixture.detectChanges();
    return {
      http,
      comp: fixture.componentInstance as never,
      store: fixture.debugElement.injector.get(CustomerEditStore),
      events,
    };
  }

  it('saves a corrected name, phone and email', async () => {
    const { http, comp, events } = openEdit();
    comp.form.patchValue({ name: '  Ravi K  ', phone: '+91 98470 99999', email: 'ravi.k@example.com' });
    const saving = comp.save();
    const req = http.expectOne('/api/customers/c1');
    expect(req.request.method).toBe('PATCH');
    expect(req.request.body).toEqual({
      name: 'Ravi K', phone: '+91 98470 99999', email: 'ravi.k@example.com', messagesAllowed: true,
    });
    req.flush({ ...CUSTOMER, name: 'Ravi K', phone: '+91 98470 99999', email: 'ravi.k@example.com' });
    await saving;
    expect(events).toEqual(['saved:Ravi K']);
    http.verify();
  });

  it('moves a vehicle to another customer, never back to the same one', async () => {
    vi.useFakeTimers();
    try {
      const { http, comp, store, events } = openEdit();
      store.startMove(CUSTOMER.vehicles[0]);
      comp.onQuery({ target: { value: 'meera' } } as unknown as Event);
      await vi.advanceTimersByTimeAsync(1000);
      const search = http.expectOne((r) => r.url === '/api/customers' && r.params.get('search') === 'meera');
      const meera: CustomerDto = { ...CUSTOMER, id: 'c2', name: 'Meera', vehicles: [] };
      search.flush([CUSTOMER, meera]);
      await vi.advanceTimersByTimeAsync(0);
      expect(store.owners().map((c) => c.id)).toEqual(['c2']);

      const moving = comp.moveTo(meera);
      const req = http.expectOne('/api/vehicles/v1');
      expect(req.request.method).toBe('PATCH');
      expect(req.request.body).toEqual({ customerId: 'c2', registrationNumber: 'KL07AB1234', makeModel: 'Swift' });
      req.flush({ ...CUSTOMER.vehicles[0], customerId: 'c2' });
      await moving;
      expect(events).toEqual(['moved']);
      http.verify();
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('JobNotesComponent', () => {
  it('keeps a note on the phone and resends it with the same id after a lost reply', async () => {
    const { http } = setup([JobDetailStore]);
    const store = TestBed.inject(JobDetailStore);
    const outbox = TestBed.inject(OutboxService);
    patchState(unprotected(store), { job: job() });
    const fixture = TestBed.createComponent(JobNotesComponent);
    fixture.componentRef.setInput('timeZone', 'Asia/Kolkata');
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      body: { setValue: (v: string) => void; value: string };
      addNote: () => Promise<void>;
    };
    comp.body.setValue('Customer approved pads');
    await comp.addNote();
    expect(comp.body.value).toBe('');
    const lost = await vi.waitFor(() => http.expectOne('/api/jobs/j1/notes'));
    const noteId = lost.request.body.noteId as string;
    lost.error(new ProgressEvent('error'));
    await vi.waitFor(() => expect(outbox.items()[0]?.attempts).toBe(1));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-testid="note-waiting"]')).not.toBeNull();

    outbox.kick(true);
    const again = await vi.waitFor(() => http.expectOne('/api/jobs/j1/notes'));
    expect(again.request.body.noteId).toBe(noteId);
    again.flush({ id: noteId, body: 'Customer approved pads', memberId: 'm1', authorName: 'Asha', createdAt: '2026-12-16T10:00:00Z' });
    await vi.waitFor(() => expect(store.job()?.notes.map((n) => n.id)).toEqual([noteId]));
    await vi.waitFor(() => expect(outbox.items()).toEqual([]));
    http.verify();
  });
});
