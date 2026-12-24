import type { HttpTestingController } from '@angular/common/http/testing';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import type { CustomerDto } from '../../../core/api/jobs.contracts';
import { CUSTOMER, job, setup, verifyNoPendingRequests } from '../jobs.testing';
import { JobDetailComponent } from '../detail/job-detail.component';
import { CustomerEditComponent } from './customer-edit.component';
import { CustomerPickerComponent } from './customer-picker.component';
import { CustomerPickerStore } from './customer-picker.store';

function finder(fixture: ComponentFixture<unknown>) {
  return <T extends HTMLElement>(id: string): T => {
    const found = document.querySelector<T>(`[data-testid="${id}"]`)
      ?? (fixture.nativeElement as HTMLElement).querySelector<T>(`[data-testid="${id}"]`);
    if (!found) {
      throw new Error(`${id} is not on the screen`);
    }
    return found;
  };
}

function type(input: HTMLInputElement, value: string): void {
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

describe('WhatsApp answer on the new customer form', () => {
  afterEach(verifyNoPendingRequests);

  it('is a labelled switch, on for every new form, and is sent with the customer', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(CustomerPickerComponent);
    fixture.detectChanges();
    const find = finder(fixture);
    const open = () => {
      find('new-customer').click();
      fixture.detectChanges();
      return find<HTMLInputElement>('new-customer-messages');
    };

    const first = open();
    expect(first.getAttribute('role')).toBe('switch');
    expect(first.labels?.[0].textContent).toContain('intake.messagesConsent');
    expect(document.getElementById(first.getAttribute('aria-describedby') ?? '')?.textContent).toContain('intake.messagesConsentHint');
    expect(first.checked).toBe(true);
    first.click();
    expect(first.checked).toBe(false);

    fixture.debugElement.injector.get(CustomerPickerStore).backToSearch();
    fixture.detectChanges();
    const second = open();
    expect(second.checked).toBe(true);

    second.click();
    type(find('new-customer-name'), 'Anu');
    type(find('new-customer-phone'), '98470 12345');
    find('save-customer').click();
    http.expectOne((r) => r.url === '/api/customers' && r.method === 'GET').flush([]);
    const post = await vi.waitFor(() => http.expectOne((r) => r.method === 'POST'));
    expect(post.request.body).toEqual({ name: 'Anu', phone: '98470 12345', email: null, messagesAllowed: false });
    post.flush({ ...CUSTOMER, id: 'c2', messagesAllowed: false, vehicles: [] });
    await fixture.whenStable();
  });
});

describe('WhatsApp answer on the edit customer form', () => {
  afterEach(verifyNoPendingRequests);

  function openEdit(messagesAllowed: CustomerDto['messagesAllowed'], contactOnly: boolean) {
    const { http } = setup();
    const fixture = TestBed.createComponent(CustomerEditComponent);
    fixture.componentRef.setInput('customer', { ...CUSTOMER, messagesAllowed });
    fixture.componentRef.setInput('contactOnly', contactOnly);
    fixture.detectChanges();
    return { http, fixture, find: finder(fixture) };
  }

  it.each([
    { saved: true, shown: true, contactOnly: false },
    { saved: false, shown: false, contactOnly: true },
    { saved: null, shown: true, contactOnly: false },
    { saved: undefined, shown: true, contactOnly: true },
  ])('shows $saved as $shown and records it only when saved', async ({ saved, shown, contactOnly }) => {
    const { http, fixture, find } = openEdit(saved, contactOnly);
    expect(find<HTMLInputElement>('edit-customer-messages').checked).toBe(shown);
    http.expectNone(() => true);

    find('save-customer-edit').click();
    const patch = http.expectOne('/api/customers/c1');
    expect((patch.request.body as { messagesAllowed: unknown }).messagesAllowed).toBe(shown);
    patch.flush({ ...CUSTOMER, messagesAllowed: shown });
    await fixture.whenStable();
  });
});

describe('WhatsApp answer edited from the job', () => {
  const answer = (blocked: string | null) => ({
    enabled: true,
    recipientPhone: '+919847012345',
    recipientKey: 'key-1',
    options: [{ kind: 'JobReceived', blocked }],
    messages: [],
  });

  const messagesRead = (http: HttpTestingController) => vi.waitFor(() => http.expectOne('/api/jobs/j1/messages'));

  it('asks again which messages may be sent after the edit is saved', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(JobDetailComponent);
    fixture.componentRef.setInput('id', 'j1');
    fixture.detectChanges();
    http.expectOne('/api/jobs/j1').flush(job());
    http.expectOne('/api/jobs/assignees').flush([]);
    fixture.detectChanges();
    const find = finder(fixture);
    (await messagesRead(http)).flush(answer('ConsentMissing'));
    await fixture.whenStable();
    expect(find('message-blocked').textContent).toContain('errors.codes.Message_ConsentMissing');

    find('job-edit-customer').click();
    fixture.detectChanges();
    (await vi.waitFor(() => http.expectOne('/api/customers/c1'))).flush({ ...CUSTOMER, messagesAllowed: null });
    await fixture.whenStable();
    find('save-customer-edit').click();
    http.expectOne((r) => r.method === 'PATCH').flush({ ...CUSTOMER, messagesAllowed: true });

    (await messagesRead(http)).flush(answer(null));
    http.match('/api/jobs/j1').forEach((r) => r.flush(job()));
    await fixture.whenStable();
    expect(find('send-message-JobReceived')).toBeTruthy();
  });
});
