import { TestBed } from '@angular/core/testing';
import type { CreatedDocumentLinkDto, DocumentKind, DocumentVersionDto } from '../../../core/api/documents.contracts';
import { JobDocumentSharePanelComponent } from './job-document-share-panel.component';
import { setup, verifyNoPendingRequests } from '../jobs.testing';

const LINK: CreatedDocumentLinkDto = {
  id: 'ln1',
  documentId: 'd1',
  url: 'https://garage.example/d/token',
  recipientEmailMasked: 'r•••@g•••.com',
  codeEmailStatus: 'Sent',
  expiresAt: '2027-01-16T00:00:00Z',
  deleteAfterDeliveryDays: 7,
  endsAt: '2027-01-16T00:00:00Z',
  createdAt: '2026-12-17T00:00:00Z',
};

function version(kind: DocumentKind): DocumentVersionDto {
  return {
    id: 'd1',
    jobId: 'j1',
    kind,
    version: 1,
    schemaVersion: 1,
    language: 'en-IN',
    content: null,
    photoCount: 0,
    pdfReady: true,
    createdAt: '2026-12-17T00:00:00Z',
    createdByName: 'Asha',
    links: [],
  };
}

describe('JobDocumentSharePanelComponent', () => {
  afterEach(() => {
    Reflect.deleteProperty(navigator, 'share');
    verifyNoPendingRequests();
  });

  for (const kind of ['Intake', 'Estimate', 'Completion'] as const) {
    it(`shares a ${kind} with its own title`, async () => {
      const share = vi.fn().mockResolvedValue(undefined);
      Object.defineProperty(navigator, 'share', { value: share, configurable: true });
      setup();
      const fixture = TestBed.createComponent(JobDocumentSharePanelComponent);
      fixture.componentRef.setInput('version', version(kind));
      fixture.componentRef.setInput('defaults', { linkDefaultDays: 30, deleteAfterDeliveryDefault: true, deleteAfterDeliveryDays: 7 });
      fixture.componentRef.setInput('createdLink', LINK);
      fixture.detectChanges();

      await (fixture.componentInstance as unknown as { shareNative(l: CreatedDocumentLinkDto): Promise<void> }).shareNative(LINK);

      expect(share).toHaveBeenCalledWith({ title: `documents.kindTitle.${kind}`, url: LINK.url });
    });
  }

  type PanelFixture = ReturnType<typeof TestBed.createComponent<JobDocumentSharePanelComponent>>;

  function typeOtherEmail(canSave: boolean): { fixture: PanelFixture; sent: unknown[] } {
    setup();
    const fixture = TestBed.createComponent(JobDocumentSharePanelComponent);
    fixture.componentRef.setInput('version', version('Completion'));
    fixture.componentRef.setInput('customerEmail', 'ravi@example.com');
    fixture.componentRef.setInput('canSaveEmailToCustomer', canSave);
    fixture.componentRef.setInput('defaults', { linkDefaultDays: 30, deleteAfterDeliveryDefault: true, deleteAfterDeliveryDays: 7 });
    fixture.detectChanges();
    const sent: unknown[] = [];
    fixture.componentInstance.createRequested.subscribe((req) => sent.push(req));
    const el = fixture.nativeElement as HTMLElement;
    const email = el.querySelector<HTMLInputElement>('[data-testid="share-recipient-email"]');
    if (!email) throw new Error('no email box');
    email.value = 'other@example.com';
    email.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    return { fixture, sent };
  }

  it('offers to save a new email to the customer while the customer can still be edited', () => {
    const { fixture, sent } = typeOtherEmail(true);
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="share-save-email-to-customer"]')).not.toBeNull();

    el.querySelector<HTMLButtonElement>('[data-testid="create-share-link"]')?.click();

    expect(sent).toEqual([expect.objectContaining({ recipientEmail: 'other@example.com', saveEmailToCustomer: true })]);
  });

  it('never saves the email to a customer that is locked once Work is complete', () => {
    const { fixture, sent } = typeOtherEmail(false);
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="share-save-email-to-customer"]')).toBeNull();

    el.querySelector<HTMLButtonElement>('[data-testid="create-share-link"]')?.click();

    expect(sent).toEqual([expect.objectContaining({ recipientEmail: 'other@example.com', saveEmailToCustomer: false })]);
  });
});
