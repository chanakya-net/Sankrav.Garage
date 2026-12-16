import { openDetail, job } from '../jobs.testing';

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

  it('does not put a note saved for one job onto the next job opened', async () => {
    const { http, store } = openDetail();
    const saving = store.addNote('Pads fitted');
    const note = http.expectOne('/api/jobs/j1/notes');

    store.load('j2');
    http.expectOne('/api/jobs/j2').flush(job({ id: 'j2', jobNumber: '1043' }));
    http.expectOne('/api/jobs/assignees').flush([]);

    const noteId = note.request.body.noteId as string;
    note.flush({ id: noteId, body: 'Pads fitted', memberId: 'm1', authorName: 'Asha', createdAt: '2026-12-16T10:00:00Z' });
    expect(await saving).toBe(false);
    expect(store.job()?.id).toBe('j2');
    expect(store.job()?.notes).toEqual([]);
    expect(store.noteSaving()).toBe(false);
    http.verify();
  });
});

