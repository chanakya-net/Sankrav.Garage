import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { JobMessageBlock, JobMessageDto, JobMessagesDto } from '../../../core/api/messages.contracts';
import { job, setup } from '../jobs.testing';
import { JobMessagesComponent } from './job-messages.component';

const URL = '/api/jobs/j1/messages';

const MESSAGE: JobMessageDto = {
  id: 'msg-1',
  kind: 'JobReceived',
  status: 'Waiting',
  outcome: null,
  recipientPhone: '+919847012345',
  requestedByName: 'Asha',
  requestedAt: '2026-12-24T05:00:00Z',
  updatedAt: '2026-12-24T05:00:00Z',
  stoppableUntil: null,
};

function answer(
  blocked: JobMessageBlock | null, messages: readonly JobMessageDto[] = [], enabled = true, recipientKey = 'key-1',
): JobMessagesDto {
  return { enabled, recipientPhone: '+919847012345', recipientKey, options: [{ kind: 'JobReceived', blocked }], messages };
}

async function mount(first: JobMessagesDto) {
  const { http } = setup();
  const fixture = TestBed.createComponent(JobMessagesComponent);
  fixture.componentRef.setInput('job', job());
  fixture.detectChanges();
  http.expectOne(URL).flush(first);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  const find = (id: string) => el.querySelector<HTMLElement>(`[data-testid="${id}"]`);
  return { http, fixture, find };
}

describe('JobMessagesComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it('sends a message that did not go when the button is pressed, and then shows the message instead of the button', async () => {
    const { http, fixture, find } = await mount(answer(null));
    http.expectNone((r) => r.method === 'POST');

    find('send-message-JobReceived')?.click();
    find('send-message-JobReceived')?.click();
    const sent = http.expectOne((r) => r.method === 'POST' && r.url === URL);
    expect(sent.request.body).toEqual({ messageId: expect.any(String), kind: 'JobReceived', recipientKey: 'key-1' });
    sent.flush(answer('AlreadySent', [MESSAGE]));
    await fixture.whenStable();

    expect(find('send-message-JobReceived')).toBeNull();
    expect(find('job-message-status')?.textContent).toContain('jobs.messages.status.Waiting');
    expect(find('job-message-news')?.textContent).toContain('jobs.messages.status.Waiting');
  });

  it('ignores an answer from before the message when it arrives after it', async () => {
    const { http, fixture, find } = await mount(answer(null));
    fixture.componentInstance.refresh();
    fixture.detectChanges();
    const early = http.expectOne((r) => r.method === 'GET');

    find('send-message-JobReceived')?.click();
    http.expectOne((r) => r.method === 'POST').flush(answer('AlreadySent', [MESSAGE]));
    await fixture.whenStable();
    if (!early.cancelled) {
      early.flush(answer(null));
    }
    await fixture.whenStable();

    expect(early.cancelled).toBe(true);
    expect(find('send-message-JobReceived')).toBeNull();
    expect(find('job-message-status')?.textContent).toContain('jobs.messages.status.Waiting');
  });

  it('does not carry the messages of one job over to another', async () => {
    const { http, fixture, find } = await mount(answer(null));
    find('send-message-JobReceived')?.click();
    const sent = http.expectOne((r) => r.method === 'POST');
    fixture.componentRef.setInput('job', job({ id: 'j2' }));
    fixture.detectChanges();
    expect(find('job-messages')).toBeNull();
    sent.flush(answer('AlreadySent', [MESSAGE]));
    http.expectOne('/api/jobs/j2/messages').flush(answer(null));
    await fixture.whenStable();
    expect(find('job-message')).toBeNull();
    expect(find('send-message-JobReceived')).not.toBeNull();
  });

  it('repeats the same message ID after a lost reply, and a new one after a refusal', async () => {
    const { http, fixture, find } = await mount(answer(null));
    const press = async (status: number): Promise<string> => {
      find('send-message-JobReceived')?.click();
      const sent = http.expectOne((r) => r.method === 'POST');
      sent.flush({ code: 'X' }, { status, statusText: 'Failed' });
      if (status === 409) {
        // A refusal means the screen is out of date, so it asks again.
        (await vi.waitFor(() => http.expectOne((r) => r.method === 'GET'))).flush(answer(null));
      }
      await fixture.whenStable();
      return (sent.request.body as { messageId: string }).messageId;
    };

    const first = await press(503);
    expect(await press(409)).toBe(first);
    expect(await press(503)).not.toBe(first);
  });

});

describe('JobMessagesComponent status', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it('makes a new request after a lost reply when the number was corrected or the first message failed', async () => {
    const { http, fixture, find } = await mount(answer(null));
    const press = async () => {
      find('send-message-JobReceived')?.click();
      const sent = http.expectOne((r) => r.method === 'POST');
      sent.flush(null, { status: 503, statusText: 'Lost' });
      await fixture.whenStable();
      return sent.request.body as { messageId: string; recipientKey: string };
    };
    const show = async (next: JobMessagesDto) => {
      fixture.componentInstance.refresh();
      fixture.detectChanges();
      http.expectOne((r) => r.method === 'GET').flush(next);
      await fixture.whenStable();
    };

    const first = await press();
    await show(answer(null, [], true, 'key-2'));
    const second = await press();
    expect(second.recipientKey).toBe('key-2');
    expect(second.messageId).not.toBe(first.messageId);

    await show(answer(null, [{ ...MESSAGE, id: second.messageId, status: 'Failed' }], true, 'key-2'));
    expect((await press()).messageId).not.toBe(second.messageId);
  });

  it('says why a number cannot get a message, and is hidden while messaging is off', async () => {
    const blocked = await mount(answer('PhoneNotIndian'));
    expect(blocked.find('send-message-JobReceived')).toBeNull();
    expect(blocked.find('message-blocked')?.textContent).toContain('Message_PhoneNotIndian');

    TestBed.resetTestingModule();
    const off = await mount(answer('Off', [], false));
    expect(off.find('job-messages')).toBeNull();
  });

  it('checks the status of a message on its way, and stops when it has arrived', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { http } = setup();
    const fixture = TestBed.createComponent(JobMessagesComponent);
    fixture.componentRef.setInput('job', job());
    fixture.detectChanges();
    http.expectOne(URL).flush(answer('AlreadySent', [MESSAGE]));
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    for (const status of ['Sent', 'Unconfirmed', 'Delivered'] as const) {
      await vi.advanceTimersByTimeAsync(5_000);
      fixture.detectChanges();
      http.expectOne(URL).flush(answer('AlreadySent', [{ ...MESSAGE, status }]));
      await vi.advanceTimersByTimeAsync(0);
      fixture.detectChanges();
    }
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('jobs.messages.status.Delivered');

    await vi.advanceTimersByTimeAsync(60_000);
    fixture.detectChanges();
    http.expectNone(URL);
  });
});

describe('JobMessagesComponent and the customer answer', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it.each(['ConsentDeclined', 'ConsentMissing'] as const)('says why there is no button when blocked with %s', async (reason) => {
    const { find } = await mount(answer(reason));
    expect(find('send-message-JobReceived')).toBeNull();
    expect(find('message-blocked')?.textContent).toContain(`errors.codes.Message_${reason}`);
  });

  it('drops an earlier refusal once the customer was edited and may be sent to again', async () => {
    const { http, fixture, find } = await mount(answer(null));
    find('send-message-JobReceived')?.click();
    http.expectOne((r) => r.method === 'POST')
      .flush({ code: 'Message.ConsentDeclined' }, { status: 409, statusText: 'Conflict' });
    (await vi.waitFor(() => http.expectOne((r) => r.method === 'GET'))).flush(answer('ConsentDeclined'));
    await fixture.whenStable();
    expect(find('send-message-JobReceived')).toBeNull();
    expect(find('job-messages')?.querySelector('ib-error-banner')?.textContent?.trim()).not.toBe('');

    fixture.componentInstance.refresh();
    fixture.detectChanges();
    http.expectOne((r) => r.method === 'GET').flush(answer(null));
    await fixture.whenStable();
    expect(find('send-message-JobReceived')).not.toBeNull();
    expect(find('job-messages')?.querySelector('ib-error-banner')?.textContent?.trim()).toBe('');
  });
});

describe('JobMessagesComponent and a message held back', () => {
  const held = (): JobMessageDto => ({
    ...MESSAGE, id: 'msg-2', kind: 'JobCancelled', stoppableUntil: new Date(Date.now() + 300_000).toISOString(),
  });

  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it('stops the message once, and then shows that the customer was not told', async () => {
    const { http, fixture, find } = await mount(answer('AlreadySent', [held(), MESSAGE]));
    expect(find('message-leaves-at')?.textContent).toContain('jobs.messages.leavesAt');

    find('stop-message')?.click();
    find('stop-message')?.click();
    http.expectOne((r) => r.method === 'POST' && r.url === `${URL}/msg-2/stop`)
      .flush(answer('AlreadySent', [{ ...held(), status: 'Stopped', stoppableUntil: null }, MESSAGE]));
    await fixture.whenStable();

    expect(find('stop-message')).toBeNull();
    expect(find('job-message-status')?.textContent).toContain('jobs.messages.status.Stopped');
  });

  it('says so when the message left first, and asks for the newest state', async () => {
    const { http, fixture, find } = await mount(answer('AlreadySent', [held()]));
    find('stop-message')?.click();
    http.expectOne((r) => r.method === 'POST')
      .flush({ code: 'Message.TooLateToStop' }, { status: 409, statusText: 'Conflict' });
    (await vi.waitFor(() => http.expectOne((r) => r.method === 'GET')))
      .flush(answer('AlreadySent', [{ ...held(), status: 'Delivered', stoppableUntil: null }]));
    await fixture.whenStable();

    expect(find('stop-message')).toBeNull();
    expect(find('job-messages')?.querySelector('ib-error-banner')?.textContent?.trim()).not.toBe('');
  });

  it('keeps checking through the whole wait, slowly, and quickly once the message leaves', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    const { http } = setup();
    const fixture = TestBed.createComponent(JobMessagesComponent);
    fixture.componentRef.setInput('job', job());
    fixture.detectChanges();
    const message = held();
    const reply = async (next: JobMessageDto) => {
      http.expectOne(URL).flush(answer('AlreadySent', [next]));
      await vi.advanceTimersByTimeAsync(0);
      fixture.detectChanges();
    };
    await reply(message);
    for (let check = 0; check < 10; check++) {
      await vi.advanceTimersByTimeAsync(5_000);
      fixture.detectChanges();
      http.expectNone(URL);
      await vi.advanceTimersByTimeAsync(25_000);
      fixture.detectChanges();
      await reply(message);
    }
    await vi.advanceTimersByTimeAsync(5_000);
    fixture.detectChanges();
    await reply({ ...message, status: 'Read', stoppableUntil: null });
    await vi.advanceTimersByTimeAsync(60_000);
    fixture.detectChanges();
    http.expectNone(URL);
  });

});

describe('JobMessagesComponent with several messages', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it('asks again when the first read got no answer, but not when it was refused', async () => {
    vi.useFakeTimers();
    const { http } = setup();
    const fixture = TestBed.createComponent(JobMessagesComponent);
    fixture.componentRef.setInput('job', job());
    const pass = async () => {
      await vi.advanceTimersByTimeAsync(30_000);
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne(URL).error(new ProgressEvent('offline'));
    await pass();
    await pass();
    http.expectOne(URL).flush(null, { status: 403, statusText: 'Forbidden' });
    await pass();
    await pass();
    http.expectNone(URL);
  });

  it('asks again when a later read got no answer, although an earlier one is on the screen', async () => {
    const { http, fixture, find } = await mount(answer('AlreadySent', [{ ...MESSAGE, status: 'Read' }]));
    vi.useFakeTimers();
    fixture.componentRef.setInput('job', job({ revision: 99 }));
    const pass = async (ms: number) => {
      await vi.advanceTimersByTimeAsync(ms);
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne(URL).error(new ProgressEvent('offline'));
    await pass(1);
    await pass(5_000);
    http.expectOne(URL).flush(answer('AlreadySent', [{ ...MESSAGE, id: 'msg-2', status: 'Failed' }]));
    await pass(1);
    expect(find('job-message-status')?.textContent).toContain('Failed');
  });

  it('names each reason once and offers a button for every message that did not go', async () => {
    const blocked = await mount({
      ...answer(null),
      options: [{ kind: 'JobReceived', blocked: 'ConsentMissing' }, { kind: 'JobDelayed', blocked: 'ConsentMissing' }],
    });
    expect((blocked.fixture.nativeElement as HTMLElement).querySelectorAll('[data-testid="message-blocked"]')).toHaveLength(1);

    TestBed.resetTestingModule();
    const failed = await mount({
      ...answer(null),
      options: [{ kind: 'JobReceived', blocked: null }, { kind: 'VehicleReady', blocked: null }],
    });
    expect(failed.find('send-message-JobReceived')).not.toBeNull();
    expect(failed.find('send-message-VehicleReady')).not.toBeNull();
  });
});
