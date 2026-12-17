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
});
