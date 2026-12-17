import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { IbConfirmService } from '@sankrav.garage/ui';
import { AuthService } from '../../../core/auth/auth.service';
import { SESSION, tick, verifyNoPendingRequests } from '../jobs.testing';
import { line, mountWork, testId, work } from './job-work.testing';

afterEach(() => verifyNoPendingRequests());

function typeInto(fixture: ComponentFixture<unknown>, el: HTMLElement, id: string, value: string): void {
  const input = testId(el, id) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  fixture.detectChanges();
}

const COVERED = work({ lines: [line({ status: 'Covered', need: 'None' })] });

describe('JobWorkComponent recording use: limits and retries', () => {
  it('caps the reason at 300 characters and needs at least 3 for a correction', async () => {
    const { fixture, el } = await mountWork(COVERED);
    (testId(el, 'record-used') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(testId(el, 'used-reason')?.getAttribute('maxlength')).toBe('300');
    expect(testId(el, 'used-reason')?.getAttribute('aria-label')).toBe('work.usedNote');
    const correction = el.querySelector('[data-testid="used-form"] input[type="checkbox"]') as HTMLInputElement;
    correction.click();
    fixture.detectChanges();
    typeInto(fixture, el, 'used-quantity', '-1');
    const save = testId(el, 'save-used') as HTMLButtonElement;

    typeInto(fixture, el, 'used-reason', 'ab');
    expect(save.disabled).toBe(true);
    typeInto(fixture, el, 'used-reason', 'abc');
    expect(save.disabled).toBe(false);
  });

  it('keeps the entry ID for an unchanged retry and makes a new one once the inputs change', async () => {
    const { http, fixture, el } = await mountWork(COVERED);
    (testId(el, 'record-used') as HTMLButtonElement).click();
    fixture.detectChanges();
    typeInto(fixture, el, 'used-quantity', '1');

    const attempt = async (): Promise<string> => {
      (testId(el, 'save-used') as HTMLButtonElement).click();
      const req = await vi.waitFor(() => http.expectOne('/api/jobs/j1/lines/l1/entries'));
      const id = req.request.body.entryId as string;
      req.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
      (await vi.waitFor(() => http.expectOne('/api/jobs/j1/work'))).flush(COVERED);
      await fixture.whenStable();
      fixture.detectChanges();
      return id;
    };

    const first = await attempt();
    const retried = await attempt();
    typeInto(fixture, el, 'used-quantity', '2');
    const changed = await attempt();
    expect(retried).toBe(first);
    expect(changed).not.toBe(first);
  });
});

describe('JobWorkComponent switching job', () => {
  it('closes the line form and the use box when another job opens', async () => {
    const { http, fixture, el } = await mountWork(COVERED);
    (testId(el, 'record-used') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(testId(el, 'used-form')).not.toBeNull();
    (testId(el, 'add-line') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(testId(el, 'line-form')).not.toBeNull();

    fixture.componentRef.setInput('jobId', 'j2');
    fixture.detectChanges();
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2', lines: [line({ status: 'Covered', need: 'None' })] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(testId(el, 'line-form')).toBeNull();
    expect(testId(el, 'used-form')).toBeNull();
    expect(testId(el, 'add-line')).not.toBeNull();
  });

  it('does not highlight lines named by a refused completion of a job the tab no longer shows', async () => {
    const { http, store } = await mountWork(work({ lines: [line({ status: 'Covered', need: 'None' })] }));

    const completing = store.complete(null, null);
    const pending = http.expectOne('/api/jobs/j1/completion');
    const loading = store.load('j2');
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2', lines: [line({ id: 'l2' })] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await loading;
    pending.flush({ code: 'Completion.LinesNeedApproval', lineIds: ['l2'] }, { status: 409, statusText: 'Conflict' });

    expect(await completing).toBe(false);
    expect(store.blockedLineIds()).toEqual([]);
  });
});

describe('JobWorkHandoverComponent difference reason', () => {
  it('enables completion only once the reason has the 3 characters the server needs', async () => {
    const differs = work({ approvedTotalPaise: 290_000, actualTotalPaise: 295_000, lines: [line({ status: 'Covered', need: 'None' })] });
    const { fixture, el } = await mountWork(differs);
    const complete = testId(el, 'complete-job') as HTMLButtonElement;

    const reason = testId(el, 'difference-reason') as HTMLTextAreaElement;
    for (const [text, disabled] of [['a', true], ['ab ', true], ['abc', false]] as const) {
      reason.value = text;
      reason.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(complete.disabled, text).toBe(disabled);
    }
  });
});

describe('JobWorkStore late answers after a switch', () => {
  const W2 = { ...SESSION, activeWorkshop: { workshopId: 'w2', name: 'Other', role: 'Owner' as const, memberId: 'm9' } };
  const DRAFT = {
    kind: 'Part' as const,
    description: 'Clip',
    reasonNeeded: null,
    impactIfNotDone: null,
    unit: 'pc',
    quantity: '1',
    unitPricePaise: null,
    favouriteId: null,
  };

  it("leaves the new job's busy flag and banner alone when the old job's write fails late", async () => {
    const { http, store } = await mountWork(work());
    const removing = store.removeLine(line());
    const old = http.expectOne('/api/jobs/j1/lines/l1');

    const loading = store.load('j2');
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2', lines: [] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await loading;
    const adding = store.addLine(DRAFT);
    const add = http.expectOne('/api/jobs/j2/lines');
    expect(store.busy()).toBe(true);

    old.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
    expect(await removing).toBe(false);
    expect(store.errorMessage()).toBeNull();
    expect(store.busy()).toBe(true);
    http.expectNone('/api/jobs/j1/work');

    add.flush(work({ jobId: 'j2', revision: 4 }));
    expect(await adding).toBe(true);
    expect(store.busy()).toBe(false);
  });

  it('drops a late success for the old job without clearing the busy flag of the new one', async () => {
    const { http, store } = await mountWork(work());
    const removing = store.removeLine(line());
    const old = http.expectOne('/api/jobs/j1/lines/l1');
    const loading = store.load('j2');
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2', lines: [] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await loading;
    const adding = store.addLine(DRAFT);
    const add = http.expectOne('/api/jobs/j2/lines');

    old.flush(work({ revision: 9 }));
    expect(await removing).toBe(false);
    expect(store.busy()).toBe(true);
    expect(store.requestStatus()).toBe('pending');
    add.flush(work({ jobId: 'j2', revision: 4 }));
    expect(await adding).toBe(true);
  });

  it('drops a late failure from the old workshop even when the same job ID is opened again', async () => {
    const { http, fixture, store } = await mountWork(work());
    const estimating = store.createEstimate();
    const old = http.expectOne('/api/jobs/j1/estimates');

    TestBed.inject(AuthService).applySession(W2);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(store.jobId()).toBe('');
    });
    const loading = store.load('j1');
    http.expectOne('/api/jobs/j1/work').flush(work({ revision: 1, lines: [] }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await loading;

    old.flush({ code: 'Completion.LinesNeedApproval', lineIds: ['l1'] }, { status: 409, statusText: 'Conflict' });
    expect(await estimating).toBe(false);
    expect(store.errorMessage()).toBeNull();
    expect(store.blockedLineIds()).toEqual([]);
    expect(store.work()?.revision).toBe(1);
    http.expectNone('/api/jobs/j1/work');
  });
});

describe('JobWorkComponent confirm questions outlived by a job switch', () => {
  async function switchTo(http: Awaited<ReturnType<typeof mountWork>>['http'], fixture: Awaited<ReturnType<typeof mountWork>>['fixture']) {
    fixture.componentRef.setInput('jobId', 'j2');
    fixture.detectChanges();
    http.expectOne('/api/jobs/j2/work').flush(work({ jobId: 'j2' }));
    await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
    await fixture.whenStable();
  }

  function heldConfirm(): (value: boolean) => void {
    let answer: (value: boolean) => void = () => undefined;
    vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockReturnValue(new Promise((r) => (answer = r)));
    return (value) => answer(value);
  }

  it('removes nothing when another job opened while "remove line?" was on screen', async () => {
    const { http, fixture, el } = await mountWork(work());
    const answer = heldConfirm();
    (testId(el, 'remove-line') as HTMLButtonElement).click();

    await switchTo(http, fixture);
    answer(true);
    await tick();
    http.expectNone((r) => r.method === 'DELETE');
  });

  it('records no use when another job opened while "record on declined work?" was on screen', async () => {
    const { http, fixture, el } = await mountWork(work({ lines: [line({ status: 'Declined', need: 'None' })] }));
    const answer = heldConfirm();
    (testId(el, 'record-used') as HTMLButtonElement).click();
    fixture.detectChanges();
    typeInto(fixture, el, 'used-quantity', '1');
    (testId(el, 'save-used') as HTMLButtonElement).click();

    await switchTo(http, fixture);
    answer(true);
    await tick();
    http.expectNone((r) => r.url.includes('/entries'));
  });
});
