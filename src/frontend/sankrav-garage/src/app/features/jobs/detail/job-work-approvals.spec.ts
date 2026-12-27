import { ESTIMATE, line, mountWork, request, testId, work } from './job-work.testing';
import { By } from '@angular/platform-browser';
import { JobWorkApprovalsComponent } from './job-work-approvals.component';
import { estimateAskedLines } from './job-work.store';
import { verifyNoPendingRequests } from '../jobs.testing';

afterEach(() => verifyNoPendingRequests());

const V2 = { ...ESTIMATE, documentId: 'est-2', version: 2, createdAt: '2026-12-17T05:30:00Z' };
const CURRENT = line({ updatedAt: '2026-12-17T05:00:00Z' });

describe('JobWorkApprovalsComponent sending a newer estimate', () => {
  it('offers to send v2 while v1 still has an open request, which sending replaces', async () => {
    const v1Open = request({ status: 'Sent', documentId: 'est-1', estimateVersion: 1, canCancel: false, canResend: false });
    const stuck = work({ estimates: [V2, ESTIMATE], lines: [CURRENT], openRequest: v1Open, requests: [v1Open] });
    const { http, el } = await mountWork(stuck);

    expect(testId(el, 'send-blocked-reason')).toBeNull();
    (testId(el, 'send-approval') as HTMLButtonElement).click();
    const sent = http.expectOne('/api/estimates/est-2/approval-requests');
    expect(sent.request.method).toBe('POST');
    sent.flush(stuck);
  });

  it('offers no second send while the open request is for the estimate shown', async () => {
    const open = request({ documentId: 'est-2', estimateVersion: 2 });
    const { el } = await mountWork(work({ estimates: [V2, ESTIMATE], lines: [CURRENT], openRequest: open, requests: [open] }));

    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'open-request')).not.toBeNull();
  });
});

describe('JobWorkStore estimate matches the waiting lines exactly', () => {
  it('is out of date when an asked line stopped waiting but another still waits', async () => {
    const twoAsked = { ...ESTIMATE, approvalLineIds: ['l1', 'l2'], needsApprovalCount: 2 };
    const changed = work({
      estimates: [twoAsked],
      lines: [CURRENT, line({ id: 'l2', status: 'Covered', need: 'None', updatedAt: '2026-12-17T05:00:00Z' })],
    });
    const { el, store } = await mountWork(changed);

    expect(estimateAskedLines(changed)).toBeNull();
    expect(store.estimateOutOfDate()).toBe(true);
    expect(testId(el, 'create-estimate')).not.toBeNull();
    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'record-approval')).toBeNull();
  });

  it('is out of date when no line waits any more but the estimate is still unanswered', async () => {
    const notPriced = line({ status: 'NotPriced', need: 'None', updatedAt: '2026-12-17T05:00:00Z' });
    const settled = work({ estimates: [ESTIMATE], lines: [notPriced] });
    const { el, store } = await mountWork(settled);

    expect(store.estimateOutOfDate()).toBe(true);
    expect(testId(el, 'create-estimate')).not.toBeNull();
    expect(testId(el, 'estimate-changed')).not.toBeNull();
  });

  it('is not out of date when nothing waits and the latest estimate was answered', async () => {
    const answered = work({
      estimates: [{ ...ESTIMATE, decision: 'Approved' }],
      lines: [line({ status: 'Covered', need: 'None' })],
    });
    const { el, store } = await mountWork(answered);
    expect(store.estimateOutOfDate()).toBe(false);
    expect(testId(el, 'create-estimate')).toBeNull();
  });

  it('matches when the waiting lines are exactly the asked ones', () => {
    const twoAsked = { ...ESTIMATE, approvalLineIds: ['l1', 'l2'], needsApprovalCount: 2 };
    const both = work({ estimates: [twoAsked], lines: [CURRENT, line({ id: 'l2', updatedAt: '2026-12-17T05:00:00Z' })] });
    expect(estimateAskedLines(both)?.map((l) => l.id)).toEqual(['l1', 'l2']);
  });
});

describe('JobWorkApprovalsComponent sending again', () => {
  const expired = (documentId: string, version: number) =>
    request({ documentId, estimateVersion: version, status: 'Expired', canResend: true, canCancel: false });

  it('offers no resend for a request about a superseded estimate', async () => {
    const { el } = await mountWork(work({ estimates: [V2, ESTIMATE], lines: [CURRENT], requests: [expired('est-1', 1)] }));
    expect(testId(el, 'past-request')).not.toBeNull();
    expect(testId(el, 'resend-approval')).toBeNull();
    expect(testId(el, 'send-approval')).not.toBeNull();
  });

  it('offers no resend once the lines moved on since the estimate', async () => {
    const changed = work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:20:00Z' })], requests: [expired('est-1', 1)] });
    const { el } = await mountWork(changed);
    expect(testId(el, 'resend-approval')).toBeNull();
    expect(testId(el, 'create-estimate')).not.toBeNull();
  });

  it('offers no resend while the link cannot be emailed', async () => {
    const blocked = work({ estimates: [ESTIMATE], lines: [CURRENT], customerPhoneUsable: false, requests: [expired('est-1', 1)] });
    const { el } = await mountWork(blocked);
    expect(testId(el, 'resend-approval')).toBeNull();
    expect(testId(el, 'send-blocked-reason')?.textContent).toContain('work.noPhoneForApproval');
  });
});

describe('JobWorkApprovalsComponent recording form', () => {
  it('closes the record form once the estimate no longer matches the job', async () => {
    const current = work({ estimates: [ESTIMATE], lines: [CURRENT] });
    const { http, el, fixture, store } = await mountWork(current);
    (testId(el, 'record-approval') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(testId(el, 'record-approval-form')).not.toBeNull();

    const reloading = store.reload();
    http.expectOne('/api/jobs/j1/work').flush(work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:20:00Z' })] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await reloading;
    fixture.detectChanges();
    expect(testId(el, 'record-approval-form')).toBeNull();
    expect(testId(el, 'save-approval')).toBeNull();
  });
});

describe('JobWorkApprovalsComponent recording form starts fresh for each estimate', () => {
  const MOVED = line({ updatedAt: '2026-12-17T05:20:00Z' });

  it('never reopens with the choices armed for v1 once v2 exists', async () => {
    const { http, el, fixture, store } = await mountWork(work({ estimates: [ESTIMATE], lines: [CURRENT] }));
    const reloadWith = async (next: ReturnType<typeof work>): Promise<void> => {
      const reloading = store.reload();
      http.expectOne('/api/jobs/j1/work').flush(next);
      await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
      await reloading;
      fixture.detectChanges();
    };
    (testId(el, 'record-approval') as HTMLButtonElement).click();
    fixture.detectChanges();
    const name = testId(el, 'approved-by') as HTMLInputElement;
    name.value = 'Ravi';
    name.dispatchEvent(new Event('input'));
    (testId(el, 'approve-line') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect((testId(el, 'save-approval') as HTMLButtonElement).disabled).toBe(false);

    // The line changed, so v1 no longer matches the job and the form steps aside...
    await reloadWith(work({ estimates: [ESTIMATE], lines: [MOVED] }));
    expect(testId(el, 'record-approval-form')).toBeNull();
    // ...and once v2 is made, the old answer must not come back armed against it.
    await reloadWith(work({ estimates: [V2, ESTIMATE], lines: [MOVED] }));
    expect(testId(el, 'record-approval-form')).toBeNull();

    (testId(el, 'record-approval') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect((testId(el, 'approved-by') as HTMLInputElement).value).toBe('');
    const form = fixture.debugElement.query(By.directive(JobWorkApprovalsComponent)).componentInstance as unknown as {
      choices(): Record<string, string>;
      notes(): Record<string, string>;
    };
    expect(form.choices()).toEqual({});
    expect(form.notes()).toEqual({});
    expect((testId(el, 'save-approval') as HTMLButtonElement).disabled).toBe(true);
  });

  it('closes a half-filled form when v2 replaces v1 directly', async () => {
    const { http, el, fixture, store } = await mountWork(work({ estimates: [ESTIMATE], lines: [CURRENT] }));
    (testId(el, 'record-approval') as HTMLButtonElement).click();
    fixture.detectChanges();
    (testId(el, 'approve-line') as HTMLButtonElement).click();
    fixture.detectChanges();

    const reloading = store.reload();
    http.expectOne('/api/jobs/j1/work').flush(work({ estimates: [V2, ESTIMATE], lines: [MOVED] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await reloading;
    fixture.detectChanges();
    expect(testId(el, 'record-approval-form')).toBeNull();
    expect(testId(el, 'record-approval')).not.toBeNull();
  });
});

describe('JobWorkApprovalsComponent why the link cannot be sent', () => {
  const noEmail = (canSendForApproval: boolean) =>
    work({
      permissions: { ...work().permissions, canSendForApproval },
      estimates: [ESTIMATE],
      lines: [CURRENT],
      customerHasEmail: false,
    });

  it('tells someone who can send, once, that the customer has no email', async () => {
    const { el } = await mountWork(noEmail(true));
    const reasons = el.querySelectorAll('[data-testid="send-blocked-reason"]');
    expect(reasons).toHaveLength(1);
    expect(reasons[0]?.textContent).toContain('work.noEmailForApproval');
    expect(el.textContent?.match(/work\.noEmailForApproval/g)).toHaveLength(1);
  });

  it('sends to a customer without an email address who gets WhatsApp messages', async () => {
    const { el } = await mountWork({ ...noEmail(true), customerGetsWhatsApp: true });
    expect(testId(el, 'send-blocked-reason')).toBeNull();
    expect(testId(el, 'send-approval')).not.toBeNull();
  });

  it('shows no send reason to someone who may not send', async () => {
    const { el } = await mountWork(noEmail(false));
    expect(testId(el, 'send-blocked-reason')).toBeNull();
    expect(el.textContent).not.toContain('work.noEmailForApproval');
  });
});
