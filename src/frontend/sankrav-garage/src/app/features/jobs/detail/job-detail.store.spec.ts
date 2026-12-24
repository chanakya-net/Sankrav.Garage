import { TestBed } from '@angular/core/testing';
import { OutboxService } from '../../../core/outbox/outbox.service';
import { openDetail, job, verifyNoPendingRequests } from '../jobs.testing';
import { work } from './job-work.testing';

describe('JobDetailStore when the person moves on', () => {
  it('keeps the job and the open edit on screen when retrying after a failed save', () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();
    store.submit({ kind: 'status', status: 'InProgress' });
    http.expectOne('/api/jobs/j1/status').flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
    expect(store.errorMessage()).not.toBeNull();

    store.reload();
    expect(store.job()?.id).toBe('j1');
    expect(store.editing()).toBe(true);
    http.expectOne('/api/jobs/j1').flush(job({ revision: 6 }));
    http.expectOne('/api/jobs/assignees').flush([]);
    expect(store.job()?.revision).toBe(6);
    expect(store.errorMessage()).toBeNull();
  });

  it('closes the open intake form when a status change cancels the job', () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();
    expect(store.editing()).toBe(true);

    store.submit({ kind: 'status', status: 'Cancelled' });
    http.expectOne('/api/jobs/j1/status').flush(job({ revision: 6, workStatus: 'Cancelled', allowedStatuses: [] }));

    expect(store.editing()).toBe(false);
    store.startEditing();
    expect(store.editing()).toBe(false);
  });

  it('keeps the open intake form when a status change leaves the job editable', () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();

    store.submit({ kind: 'status', status: 'InProgress' });
    http.expectOne('/api/jobs/j1/status').flush(job({ revision: 6, workStatus: 'InProgress' }));

    expect(store.editing()).toBe(true);
  });

  it('closes the open intake form when a reload finds the job delivered', () => {
    const { http, comp, store } = openDetail();
    comp.startEdit();

    store.reload();
    http.expectOne('/api/jobs/j1').flush(job({ revision: 6, workStatus: 'Delivered', allowedStatuses: [] }));
    http.expectOne('/api/jobs/assignees').flush([]);

    expect(store.editing()).toBe(false);
  });

  it('does not put a note saved for one job onto the next job opened', async () => {
    const { http, store } = openDetail();
    expect(await store.addNote('Pads fitted')).toBe(true);
    expect(store.noteSaving()).toBe(false);
    const note = await vi.waitFor(() => http.expectOne('/api/jobs/j1/notes'));

    store.load('j2');
    http.expectOne('/api/jobs/j2').flush(job({ id: 'j2', jobNumber: '1043' }));
    http.expectOne('/api/jobs/assignees').flush([]);

    const noteId = note.request.body.noteId as string;
    note.flush({ id: noteId, body: 'Pads fitted', memberId: 'm1', authorName: 'Asha', createdAt: '2026-12-16T10:00:00Z' });
    const outbox = TestBed.inject(OutboxService);
    await vi.waitFor(() => expect(outbox.items()).toEqual([]));
    expect(store.job()?.id).toBe('j2');
    expect(store.job()?.notes).toEqual([]);
    verifyNoPendingRequests();
  });

  it('shows a note sent by the queue on the job that is open', async () => {
    const { http, store } = openDetail();
    await store.addNote('Pads fitted');
    const note = await vi.waitFor(() => http.expectOne('/api/jobs/j1/notes'));
    const noteId = note.request.body.noteId as string;
    note.flush({ id: noteId, body: 'Pads fitted', memberId: 'm1', authorName: 'Asha', createdAt: '2026-12-16T10:00:00Z' });
    await vi.waitFor(() => expect(store.job()?.notes.map((n) => n.id)).toEqual([noteId]));
    verifyNoPendingRequests();
  });
});

describe('JobDetailStore when Work locks the job', () => {
  for (const workStatus of ['Delivered', 'Cancelled'] as const) {
    it(`closes the open intake form at once when Work reports the job ${workStatus}`, () => {
      const { http, comp, store } = openDetail();
      comp.startEdit();
      expect(store.editing()).toBe(true);

      store.workChanged(work({ workStatus, revision: 7 }));

      expect(store.editing()).toBe(false);
      expect(store.isClosed()).toBe(true);
      expect(store.canReopen()).toBe(false);
      expect(store.canEditIntake()).toBe(false);
      expect(store.job()?.allowedStatuses).toEqual([]);
      http.expectOne('/api/jobs/j1').flush(job({ revision: 7, workStatus, allowedStatuses: [] }));
      http.expectOne('/api/jobs/assignees').flush([]);
      expect(store.editing()).toBe(false);
    });
  }
});
