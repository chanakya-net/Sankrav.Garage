import { TestBed } from '@angular/core/testing';
import type { WorkshopRole } from '../../../core/api/garage.contracts';
import { AuthService } from '../../../core/auth/auth.service';
import { SESSION, job, openDetail, setup, verifyNoPendingRequests } from '../jobs.testing';
import { JobDetailComponent } from './job-detail.component';
import { JobDetailStore } from './job-detail.store';
import { ESTIMATE, line, mountWork, request, testId, work } from './job-work.testing';

afterEach(() => verifyNoPendingRequests());

function lockedJob(role: WorkshopRole) {
  const { http } = setup();
  const activeWorkshop = { workshopId: 'w1', memberId: 'm1', role, name: 'Apex' };
  TestBed.inject(AuthService).applySession({ ...SESSION, activeWorkshop, workshops: [activeWorkshop] });
  const fixture = TestBed.createComponent(JobDetailComponent);
  fixture.componentRef.setInput('id', 'j1');
  fixture.detectChanges();
  http.expectOne('/api/jobs/j1').flush(job({ workStatus: 'WorkComplete' }));
  if (role !== 'Mechanic') http.expectOne('/api/jobs/assignees').flush([]);
  fixture.detectChanges();
  return { http, fixture, store: fixture.debugElement.injector.get(JobDetailStore), el: fixture.nativeElement as HTMLElement };
}

describe('WorkComplete job lock', () => {
  for (const role of ['Owner', 'Manager', 'Adviser', 'Mechanic'] as const) {
    it(`limits ${role} to permitted transitions even when a stale response allows cancellation`, async () => {
      const { http, store, el } = lockedJob(role);
      expect(testId(el, 'edit-intake')).toBeNull();
      expect(testId(el, 'job-edit-customer')).toBeNull();
      expect(testId(el, 'move-Cancelled')).toBeNull();
      expect(el.querySelector('#job-delay-label')).toBeNull();
      expect(await store.addNote('Late note')).toBe(false);
      store.submit({ kind: 'assignment', memberId: 'm2' });
      store.submit({ kind: 'delay', delayReason: 'WaitingForParts' });
      store.submit({ kind: 'status', status: 'Cancelled' });
      store.submit({ kind: 'status', status: 'InProgress', delayReason: 'WaitingForParts' });
      http.expectNone((r) => r.method !== 'GET');
      store.submit({ kind: 'status', status: 'InProgress' });
      if (role === 'Owner' || role === 'Manager') {
        expect(testId(el, 'move-InProgress')).not.toBeNull();
        const move = http.expectOne('/api/jobs/j1/status');
        expect(move.request.body).toEqual({ expectedRevision: 5, status: 'InProgress' });
        move.flush(job({ workStatus: 'InProgress', revision: 6 }));
        expect(store.canEditIntake()).toBe(true);
      } else {
        expect(testId(el, 'move-InProgress')).toBeNull();
        http.expectNone('/api/jobs/j1/status');
      }
    });
  }

  it('keeps a newer completion locked when the previous change and an old detail read arrive late', () => {
    const { http, store } = openDetail();
    store.submit({ kind: 'assignment', memberId: 'm2' });
    const change = http.expectOne('/api/jobs/j1/assignment');
    store.workChanged(work({ workStatus: 'WorkComplete', revision: 7 }));
    expect(store.workComplete()).toBe(true);
    change.flush(job({ revision: 6 }));
    http.expectOne('/api/jobs/j1').flush(job({ revision: 6 }));
    http.expectOne('/api/jobs/assignees').flush([]);
    expect(store.workComplete()).toBe(true);
    expect(store.canEditIntake()).toBe(false);
    expect(store.job()?.revision).toBe(7);
  });

  it('settles a stale command response without overwriting the newer job', () => {
    const { http, store } = openDetail();
    store.submit({ kind: 'assignment', memberId: 'm2' });
    expect(store.busy()).toBe(true);
    http.expectOne('/api/jobs/j1/assignment').flush(job({ revision: 4 }));
    expect(store.busy()).toBe(false);
    expect(store.job()?.revision).toBe(5);
  });

  it('prevents an old intake form from being reapplied to a completed job', () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();
    comp.saveIntake();
    const current = job({ workStatus: 'WorkComplete', revision: 6 });
    http.expectOne('/api/jobs/j1/intake').flush(
      { code: 'Job.RevisionConflict', current }, { status: 409, statusText: 'Conflict' },
    );
    expect(store.workComplete()).toBe(true);
    store.applyMine();
    expect(store.editing()).toBe(false);
    http.expectNone('/api/jobs/j1/intake');
  });

});

describe('WorkComplete handover', () => {
  it('blocks work and approval writes even with permissive capabilities, and delivers only with the frozen bill', async () => {
    const completed = work({
      workStatus: 'WorkComplete',
      estimates: [ESTIMATE],
      requests: [request()],
      handover: {
        ...work().handover,
        completedAt: '2026-12-17T05:11:00Z',
        latestCompletionDocumentId: 'doc-1',
        latestCompletionVersion: 1,
        externalBillNumber: 'INV-77',
      },
    });
    const { http, store, el } = await mountWork(completed);
    for (const action of [
      'add-line', 'record-used', 'create-estimate', 'record-approval', 'resend-approval',
      'cancel-approval', 'complete-job', 'bill-number',
    ]) expect(testId(el, action)).toBeNull();
    expect(testId(el, 'approval-requests')).not.toBeNull();
    expect(await store.removeLine(line())).toBe(false);
    expect(await store.cancelRequest('ar1')).toBe(false);
    expect(await store.createEstimate()).toBe(false);
    expect(await store.complete(null, 'new')).toBe(false);
    const action = store.deliver();
    const delivery = http.expectOne('/api/jobs/j1/delivery');
    expect(delivery.request.body).toEqual({ expectedRevision: completed.revision, externalBillNumber: 'INV-77' });
    delivery.flush({ ...completed, workStatus: 'Delivered' });
    expect(await action).toBe(true);
  });

  it('cannot deliver an obsolete completion after reopening', async () => {
    const { store, el } = await mountWork(work({
      handover: { ...work().handover, latestCompletionVersion: 1, completedAt: '2026-12-17T05:11:00Z' },
    }));
    expect(testId(el, 'deliver-job')).toBeNull();
    expect(await store.deliver()).toBe(false);
  });
});
