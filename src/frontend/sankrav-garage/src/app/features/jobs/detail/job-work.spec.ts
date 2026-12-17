import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { IbConfirmService } from '@sankrav.garage/ui';
import type { FavouriteDto } from '../../../core/api/work.contracts';
import { AuthService } from '../../../core/auth/auth.service';
import { JobWorkHandoverComponent } from './job-work-handover.component';
import { estimateApprovalLines, estimateAskedLines } from './job-work.store';
import { ESTIMATE, line, mountWork, request, testId, work } from './job-work.testing';
import { SESSION, verifyNoPendingRequests } from '../jobs.testing';

afterEach(() => verifyNoPendingRequests());

describe('JobWorkComponent & JobWorkStore', () => {
  it('shows no prices and sends no price when the owner hides prices from mechanics', async () => {
    // The server gives a mechanic with prices hidden no right to send or resend an approval link.
    const hidden = work({
      permissions: { ...work().permissions, canSeePrices: false, canSetPrices: false, canSendForApproval: false },
      plannedTotalPaise: null,
      approvedTotalPaise: null,
      actualTotalPaise: null,
      lines: [line({ unitPricePaise: null, plannedTotalPaise: null, updatedAt: '2026-12-17T05:00:00Z' })],
      estimates: [{ ...ESTIMATE, totalPaise: null, needsApprovalPaise: null }],
      requests: [request({ status: 'Expired', canResend: false, canCancel: false })],
    });
    const { http, fixture, store, el } = await mountWork(hidden);

    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'resend-approval')).toBeNull();
    expect(testId(el, 'create-estimate')).toBeNull();
    expect(el.querySelector('[data-testid="prices-hidden-banner"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="work-totals"]')).toBeNull();
    expect(el.textContent).not.toContain('₹');

    (el.querySelector('[data-testid="add-line"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="line-price"]')).toBeNull();
    expect(el.querySelector('[data-testid="prices-hidden-hint"]')).not.toBeNull();

    const saving = store.addLine({
      kind: 'Labour',
      description: 'Bleed brakes',
      reasonNeeded: 'Air in lines',
      impactIfNotDone: 'Soft pedal',
      unit: 'hr',
      quantity: '0.5',
      unitPricePaise: null,
      favouriteId: null,
    });
    const req = http.expectOne('/api/jobs/j1/lines');
    expect(req.request.body).toMatchObject({ expectedRevision: 3, quantity: '0.5', unitPricePaise: null });
    req.flush({ ...hidden, revision: 4 });
    expect(await saving).toBe(true);
    expect(store.work()?.revision).toBe(4);
  });

  it('offers no "Make estimate" to a mechanic with prices hidden, even when one is due', async () => {
    // The server refuses them (403 Approval.PricesHidden) and gives them no right to send (canSendForApproval false).
    const due = work({
      permissions: { ...work().permissions, canSeePrices: false, canSetPrices: false, canSendForApproval: false },
      plannedTotalPaise: null,
      approvedTotalPaise: null,
      actualTotalPaise: null,
      lines: [line({ unitPricePaise: null, plannedTotalPaise: null })],
      estimates: [],
    });
    const { el, store } = await mountWork(due);

    expect(store.estimateOutOfDate()).toBe(true);
    expect(testId(el, 'create-estimate')).toBeNull();
  });

  it('keeps the same request key when making an estimate is retried', async () => {
    const { http, store } = await mountWork(work());

    const first = store.createEstimate();
    const failed = http.expectOne('/api/jobs/j1/estimates');
    const key = failed.request.body.requestKey as string;
    failed.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
    // A failed estimate reloads the tab quietly; nothing changed, so the retry is the same request.
    (await vi.waitFor(() => http.expectOne('/api/jobs/j1/work'))).flush(work());
    expect(await first).toBe(false);

    const second = store.createEstimate();
    const retried = http.expectOne('/api/jobs/j1/estimates');
    expect(retried.request.body.requestKey).toBe(key);
    retried.flush({ document: {}, replayed: false, work: work({ revision: 4 }) });
    expect(await second).toBe(true);
    expect(store.estimateKey()).toBeNull();
  });

});

describe('JobWorkComponent recording use and handing over', () => {
  it('asks before recording use on declined work and sends the confirmation', async () => {
    const declined = work({ lines: [line({ status: 'Declined', need: 'None' })] });
    const { http, fixture, el } = await mountWork(declined);
    const confirm = vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockResolvedValue(true);

    (el.querySelector('[data-testid="record-used"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    const input = el.querySelector('[data-testid="used-quantity"]') as HTMLInputElement;
    input.value = '1';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    (el.querySelector('[data-testid="save-used"]') as HTMLButtonElement).click();

    const req = await vi.waitFor(() => http.expectOne('/api/jobs/j1/lines/l1/entries'));
    expect(confirm).toHaveBeenCalled();
    expect(req.request.body).toMatchObject({ quantity: '1', kind: 'Used', confirmDeclined: true });
    expect(typeof req.request.body.entryId).toBe('string');
    req.flush(declined);
  });

  it('needs a reason before completing when the final amount differs from the approved one', async () => {
    const differs = work({
      approvedTotalPaise: 290_000,
      actualTotalPaise: 295_000,
      lines: [line({ status: 'Covered', need: 'None', usedQuantity: '1' })],
    });
    const { fixture, el } = await mountWork(differs);

    const complete = el.querySelector('[data-testid="complete-job"]') as HTMLButtonElement;
    expect(el.querySelector('[data-testid="difference-reason"]')).not.toBeNull();
    expect(complete.disabled).toBe(true);

    const reason = el.querySelector('[data-testid="difference-reason"]') as HTMLTextAreaElement;
    reason.value = 'Extra clip needed';
    reason.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(complete.disabled).toBe(false);
  });
});

describe('JobWorkStore loads, retries and workshop switches', () => {
  it('drops a slow load for the previous job when another job opens', async () => {
    const { http, store } = await mountWork(work());

    const first = store.load('j2');
    const slow = http.expectOne('/api/jobs/j2/work');
    const second = store.load('j3');
    expect(slow.cancelled).toBe(true);
    http.expectOne('/api/jobs/j3/work').flush(work({ jobId: 'j3' }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await Promise.all([first, second]);

    expect(store.jobId()).toBe('j3');
    expect(store.work()?.jobId).toBe('j3');
    expect(store.errorMessage()).toBeNull();
  });

  it('ignores the answer to a write for a job the tab no longer shows', async () => {
    const { http, store } = await mountWork(work());

    const saving = store.removeLine(line());
    const pending = http.expectOne('/api/jobs/j1/lines/l1');
    const loading = store.load('j2');
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2', lines: [] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await loading;
    pending.flush(work({ revision: 9 }));

    expect(await saving).toBe(false);
    expect(store.work()?.jobId).toBe('j2');
  });

  it('empties the tab when the active workshop changes', async () => {
    const { fixture, store } = await mountWork(work());
    expect(store.work()).not.toBeNull();

    TestBed.inject(AuthService).applySession({
      ...SESSION,
      activeWorkshop: { workshopId: 'w2', name: 'Other', role: 'Owner', memberId: 'm9' },
    });
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(store.work()).toBeNull();
    });
    expect(store.jobId()).toBe('');
  });

  it('ignores a second tap while an estimate is being made', async () => {
    const { http, store } = await mountWork(work());

    const first = store.createEstimate();
    expect(await store.createEstimate()).toBe(false);
    const sent = http.match('/api/jobs/j1/estimates');
    expect(sent).toHaveLength(1);
    sent[0].flush({ document: {}, replayed: false, work: work({ revision: 4 }) });
    expect(await first).toBe(true);
  });

});

const PADS: FavouriteDto = {
  id: 'f1',
  kind: 'Part',
  description: 'Front brake pads',
  reasonNeeded: null,
  impactIfNotDone: null,
  unit: 'set',
  unitPricePaise: 180_000,
};

describe('JobWorkStore reloads of the same job', () => {
  it('keeps the shown favourites when a reload of the same job cuts the previous one short', async () => {
    const { http, store } = await mountWork(work());
    const first = store.reload();
    http.expectOne('/api/jobs/j1/work').flush(work());
    (await vi.waitFor(() => http.expectOne('/api/favourites'))).flush([PADS]);
    await first;
    expect(store.favourites()).toEqual([PADS]);

    const cut = store.reload();
    http.expectOne('/api/jobs/j1/work').flush(work());
    const slow = await vi.waitFor(() => http.expectOne('/api/favourites'));
    const next = store.reload();
    expect(slow.cancelled).toBe(true);
    await cut;
    // The cut-short load must not blank the list while the newer one is still on its way.
    expect(store.favourites()).toEqual([PADS]);

    http.expectOne('/api/jobs/j1/work').flush(work());
    (await vi.waitFor(() => http.expectOne('/api/favourites'))).flush([PADS]);
    await next;
    expect(store.favourites()).toEqual([PADS]);
  });
});

describe('JobWorkStore request keys', () => {
  it('makes a new request key once the job moved on, so a retry is never refused as a reused key', async () => {
    const { http, store } = await mountWork(work());

    const first = store.createEstimate();
    const failed = http.expectOne('/api/jobs/j1/estimates');
    const key = failed.request.body.requestKey as string;
    failed.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
    (await vi.waitFor(() => http.expectOne('/api/jobs/j1/work'))).flush(work({ revision: 5 }));
    expect(await first).toBe(false);
    expect(store.work()?.revision).toBe(5);

    const second = store.createEstimate();
    const retried = http.expectOne('/api/jobs/j1/estimates');
    expect(retried.request.body.expectedRevision).toBe(5);
    expect(retried.request.body.requestKey).not.toBe(key);
    retried.flush({ document: {}, replayed: false, work: work({ revision: 6 }) });
    expect(await second).toBe(true);
  });

  it('keeps the completion key for the same inputs and changes it when the reason changes', async () => {
    const differs = work({ approvedTotalPaise: 100, actualTotalPaise: 200, lines: [line({ status: 'Covered', need: 'None' })] });
    const { http, store } = await mountWork(differs);
    const fail = async (reason: string): Promise<string> => {
      const call = store.complete(reason, null);
      const req = http.expectOne('/api/jobs/j1/completion');
      const key = req.request.body.requestKey as string;
      req.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
      (await vi.waitFor(() => http.expectOne('/api/jobs/j1/work'))).flush(differs);
      expect(await call).toBe(false);
      return key;
    };

    const a = await fail('Extra clip');
    const b = await fail('Extra clip');
    const c = await fail('Extra clip and bolt');
    expect(b).toBe(a);
    expect(c).not.toBe(a);
  });
});

describe('JobWorkComponent estimates and approval requests', () => {
  it('offers a new estimate when lines changed after an unanswered estimate', async () => {
    const changed = work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:20:00Z' })] });
    const { el, store } = await mountWork(changed);

    expect(store.estimateOutOfDate()).toBe(true);
    expect(estimateAskedLines(changed)).toBeNull();
    expect(testId(el, 'create-estimate')).not.toBeNull();
    expect(testId(el, 'estimate-changed')).not.toBeNull();
    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'record-approval')).toBeNull();
  });

  it('records against the lines the estimate asked about, by their frozen IDs', () => {
    const edited = work({
      estimates: [ESTIMATE],
      lines: [line({ updatedAt: '2026-12-17T05:20:00Z' }), line({ id: 'l2', description: 'Clip' })],
    });
    expect(estimateApprovalLines(edited)?.map((l) => l.id)).toEqual(['l1']);
    expect(estimateApprovalLines(work({ estimates: [ESTIMATE], lines: [line({ id: 'l2' })] }))).toBeNull();
    expect(estimateApprovalLines(work({ estimates: [{ ...ESTIMATE, decision: 'Approved' }], lines: [line()] }))).toBeNull();
  });

  it('offers no new estimate while the unanswered estimate still shows every waiting line', async () => {
    const current = work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })] });
    const { el, store } = await mountWork(current);

    expect(store.estimateOutOfDate()).toBe(false);
    expect(testId(el, 'create-estimate')).toBeNull();
    expect(testId(el, 'send-approval')).not.toBeNull();
  });

  it('offers a new estimate when a line was added after an unanswered estimate', async () => {
    const added = work({
      estimates: [ESTIMATE],
      lines: [line({ updatedAt: '2026-12-17T05:00:00Z' }), line({ id: 'l2', description: 'Clip', updatedAt: '2026-12-17T05:00:00Z' })],
    });
    const { store } = await mountWork(added);
    expect(store.estimateOutOfDate()).toBe(true);
  });

});

describe('JobWorkComponent approval requests', () => {
  it('keeps an expired request on screen and sends it again', async () => {
    const expired = work({
      estimates: [ESTIMATE],
      lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })],
      requests: [request({ status: 'Expired', canResend: true, canCancel: false })],
    });
    const { http, el, fixture } = await mountWork(expired);

    const row = testId(el, 'past-request');
    expect(row?.getAttribute('data-status')).toBe('Expired');
    expect(testId(el, 'request-times')?.textContent).toContain('work.requestSentAt');
    expect(testId(el, 'cancel-approval')).toBeNull();
    // The expired request's own "Send again" replaces the send button.
    expect(testId(el, 'send-approval')).toBeNull();

    (testId(el, 'resend-approval') as HTMLButtonElement).click();
    const resend = http.expectOne('/api/approval-requests/ar1/resend');
    expect(resend.request.method).toBe('POST');
    resend.flush(work({ ...expired, revision: 4, openRequest: request(), requests: [request()] }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(testId(el, 'open-request')).not.toBeNull();
  });

  it('lists locked and cancelled requests with their status', async () => {
    const history = work({
      estimates: [ESTIMATE],
      lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })],
      requests: [
        request({ id: 'ar2', status: 'Locked', canResend: true, canCancel: false }),
        request({ status: 'Cancelled', canResend: false, canCancel: false }),
      ],
    });
    const { el } = await mountWork(history);

    const statuses = Array.from(el.querySelectorAll('[data-testid="past-request"]')).map((r) => r.getAttribute('data-status'));
    expect(statuses).toEqual(['Locked', 'Cancelled']);
    expect(el.querySelectorAll('[data-testid="resend-approval"]')).toHaveLength(1);
  });

  it('says why the approval link cannot be emailed when the phone number is unusable', async () => {
    const unusable = work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })], customerPhoneUsable: false });
    const { el } = await mountWork(unusable);

    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'send-blocked-reason')?.textContent).toContain('work.noPhoneForApproval');
  });

  it('offers no resend to someone who may not send for approval', async () => {
    const mechanic = work({
      permissions: { ...work().permissions, canSendForApproval: false },
      estimates: [ESTIMATE],
      lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })],
      requests: [request({ status: 'Expired', canResend: true, canCancel: false })],
    });
    const { el } = await mountWork(mechanic);
    expect(testId(el, 'past-request')).not.toBeNull();
    expect(testId(el, 'resend-approval')).toBeNull();
    expect(testId(el, 'send-approval')).toBeNull();
    expect(testId(el, 'create-estimate')).toBeNull();
  });
});

describe('JobWorkComponent staff answers and completion', () => {
  it('records a staff answer for the lines the estimate asked about, with a note per item', async () => {
    const current = work({ estimates: [ESTIMATE], lines: [line({ updatedAt: '2026-12-17T05:00:00Z' })] });
    const { http, el, fixture } = await mountWork(current);

    (testId(el, 'record-approval') as HTMLButtonElement).click();
    fixture.detectChanges();
    const name = testId(el, 'approved-by') as HTMLInputElement;
    name.value = 'Ravi';
    name.dispatchEvent(new Event('input'));
    (testId(el, 'approve-line') as HTMLButtonElement).click();
    const note = testId(el, 'approval-item-note') as HTMLInputElement;
    note.value = 'Said yes on the call';
    note.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    (testId(el, 'save-approval') as HTMLButtonElement).click();

    const req = http.expectOne('/api/estimates/est-1/approval');
    expect(req.request.body.items).toEqual([{ jobLineId: 'l1', decision: 'Approved', note: 'Said yes on the call' }]);
    expect(testId(el, 'approval-evidence')?.getAttribute('maxlength')).toBe('200');
    expect(testId(el, 'approval-item-note')?.getAttribute('maxlength')).toBe('200');
    req.flush(current);
  });

  it('highlights the lines the server names when completion needs their approval first', async () => {
    const pending = work({ lines: [line({ status: 'Covered', need: 'None' }), line({ id: 'l2', description: 'Clip' })] });
    const { http, el, fixture, store } = await mountWork(pending);

    const completing = store.complete(null, null);
    http
      .expectOne('/api/jobs/j1/completion')
      .flush({ code: 'Completion.LinesNeedApproval', lineIds: ['l2'] }, { status: 409, statusText: 'Conflict' });
    (await vi.waitFor(() => http.expectOne('/api/jobs/j1/work'))).flush(pending);
    expect(await completing).toBe(false);
    fixture.detectChanges();

    const blocked = Array.from(el.querySelectorAll('[data-testid="work-line"]')).map((a) => a.getAttribute('data-blocked'));
    expect(blocked).toEqual([null, 'true']);
    expect(testId(el, 'line-blocks-completion')).not.toBeNull();
  });
});

describe('JobWorkComponent declined work and use entries', () => {
  it('strikes through a declined line, warns not to do it and shows what the customer said', async () => {
    const declined = line({
      status: 'Declined',
      need: 'None',
      decision: {
        decision: 'Declined',
        quantity: '1',
        unitPricePaise: 180_000,
        customerNote: 'Will do it next month',
        customerComment: 'Only the brakes this time',
        method: 'OnlineLink',
        estimateVersion: 1,
        at: '2026-12-17T06:00:00Z',
      },
    });
    const { el } = await mountWork(work({ lines: [declined] }));

    expect(testId(el, 'line-title')?.classList.contains('line-through')).toBe(true);
    expect(testId(el, 'declined-warning')?.textContent).toContain('work.declinedWarning');
    expect(testId(el, 'line-customer-note')?.textContent).toContain('Will do it next month');
    expect(testId(el, 'line-customer-comment')?.textContent).toContain('Only the brakes this time');
  });

  it('does not strike through or warn on approved work', async () => {
    const { el } = await mountWork(work({ lines: [line({ status: 'Covered', need: 'None' })] }));
    expect(testId(el, 'line-title')?.classList.contains('line-through')).toBe(false);
    expect(testId(el, 'declined-warning')).toBeNull();
  });

  it('shows when each use was recorded and marks use on declined work', async () => {
    const used = line({
      status: 'Declined',
      need: 'None',
      entries: [
        {
          id: 'e1',
          lineId: 'l1',
          quantity: '1',
          kind: 'Used',
          reason: null,
          onDeclinedLine: true,
          memberId: 'm2',
          memberName: 'Manu',
          createdAt: '2026-12-17T07:30:00Z',
        },
      ],
    });
    const { el } = await mountWork(work({ lines: [used] }));

    expect(testId(el, 'entry-time')?.getAttribute('datetime')).toBe('2026-12-17T07:30:00Z');
    expect(testId(el, 'entry-time')?.textContent?.trim()).not.toBe('');
    expect(testId(el, 'entry-on-declined')).not.toBeNull();
  });

  it('clears what was typed for handover when another job opens', async () => {
    const { http, fixture } = await mountWork(work({ lines: [line({ status: 'Covered', need: 'None' })] }));
    const handover = fixture.debugElement.query(By.directive(JobWorkHandoverComponent)).componentInstance as unknown as {
      billNumber: { set(v: string): void; (): string };
      differenceReason: { set(v: string): void; (): string };
    };
    handover.billNumber.set('INV-9');
    handover.differenceReason.set('Extra clip');

    fixture.componentRef.setInput('jobId', 'j2');
    fixture.detectChanges();
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2' }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await fixture.whenStable();
    fixture.detectChanges();

    const shown = fixture.debugElement.query(By.directive(JobWorkHandoverComponent)).componentInstance as unknown as typeof handover;
    expect(shown.billNumber()).toBe('');
    expect(shown.differenceReason()).toBe('');
    const bill = (fixture.nativeElement as HTMLElement).querySelector('[data-testid="bill-number"]') as HTMLInputElement;
    expect(bill.value).toBe('');
  });
});
