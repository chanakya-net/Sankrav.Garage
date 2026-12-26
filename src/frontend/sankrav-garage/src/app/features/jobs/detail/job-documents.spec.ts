import type { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { IbConfirmService } from '@sankrav.garage/ui';
import type { CreatedDocumentLinkDto, DocumentVersionDto, JobDocumentsDto } from '../../../core/api/documents.contracts';
import { JobDetailStore } from './job-detail.store';
import { JobDocumentsComponent } from './job-documents.component';
import { JobDocumentsStore } from './job-documents.store';
import { job, setup } from '../jobs.testing';

const SAMPLE_VERSION: DocumentVersionDto = {
  id: 'doc-1',
  jobId: 'j1',
  kind: 'Intake',
  version: 1,
  schemaVersion: 1,
  language: 'en-IN',
  content: {
    workshop: { name: 'Apex Motors', phone: '9999999999', address: 'Main Rd', timeZone: 'Asia/Kolkata' },
    jobNumber: '1042',
    jobOpenedAt: '2026-12-15T04:30:00Z',
    expectedHandover: null,
    customerName: 'Ravi Kumar',
    customerPhone: '+91 98470 12345',
    vehicleRegistration: 'KL07AB1234',
    vehicleMakeModel: 'Swift',
    odometerKm: 42000,
    fuelLevel: 4,
    complaint: 'Brake noise',
    requestedWork: null,
    belongings: null,
    existingDamage: null,
    photos: [],
  },
  photoCount: 0,
  pdfReady: true,
  createdAt: '2026-12-15T05:00:00Z',
  createdByName: 'Asha',
  links: [
    {
      id: 'link-1',
      documentId: 'doc-1',
      recipientEmailMasked: 'r•••@e•••.com',
      codeEmailStatus: 'Sent',
      codeSentAt: '2026-12-15T05:01:00Z',
      isLocked: false,
      lockedUntilResend: false,
      lockedUntil: null,
      expiresAt: '2027-01-14T05:00:00Z',
      deleteAfterDeliveryDays: 7,
      endsAt: '2027-01-14T05:00:00Z',
      revokedAt: null,
      endedAt: null,
      endReason: null,
      createdAt: '2026-12-15T05:00:30Z',
      createdByName: 'Asha',
    },
  ],
};

const SAMPLE_JOB_DOCS: JobDocumentsDto = {
  jobId: 'j1',
  defaultLanguage: 'en-IN',
  linkDefaults: { linkDefaultDays: 30, deleteAfterDeliveryDefault: true, deleteAfterDeliveryDays: 7 },
  versions: [SAMPLE_VERSION],
};

function mountDocuments(reloadSpy: ReturnType<typeof vi.fn>) {
  const { http } = setup([{ provide: JobDetailStore, useValue: { reload: reloadSpy } }]);
  const fixture = TestBed.createComponent(JobDocumentsComponent);
  fixture.componentRef.setInput('job', job());
  fixture.componentRef.setInput('canShare', true);
  fixture.detectChanges();
  http.expectOne('/api/jobs/j1/documents').flush(SAMPLE_JOB_DOCS);
  http.expectOne('/api/jobs/j1/photos').flush([]);
  fixture.detectChanges();
  return { http, fixture, store: fixture.debugElement.injector.get(JobDocumentsStore) };
}

describe('JobDocumentsComponent & JobDocumentsStore', () => {
  it('previews and creates a frozen version reusing its request key', async () => {
    const reloadSpy = vi.fn();
    const { http, store } = mountDocuments(reloadSpy);
    expect(store.versions().length).toBe(1);

    const previewP = store.requestPreview(5);
    const previewReq = http.expectOne('/api/jobs/j1/documents/preview');
    expect(previewReq.request.body).toMatchObject({ kind: 'Intake', expectedRevision: 5, language: 'en-IN', photoIds: [] });
    previewReq.flush({
      kind: 'Intake',
      jobRevision: 5,
      schemaVersion: 1,
      language: 'en-IN',
      content: SAMPLE_VERSION.content,
      photos: [],
    });
    await previewP;
    const key = store.pendingRequestKey();
    expect(key).toBeTruthy();

    const createP = store.createVersion(5, reloadSpy);
    const createReq = http.expectOne('/api/jobs/j1/documents');
    expect(createReq.request.body.requestKey).toBe(key);
    createReq.flush({ ...SAMPLE_VERSION, id: 'doc-2', version: 2 });
    await createP;
    http.expectOne('/api/jobs/j1/documents').flush(SAMPLE_JOB_DOCS);
    http.expectOne('/api/jobs/j1/photos').flush([]);
    http.verify();
  });
});

describe('JobDocumentsStore link actions', () => {
  it('creates a share link, resends an access code, and confirms before revoking', async () => {
    const reloadSpy = vi.fn();
    const { http, fixture, store } = mountDocuments(reloadSpy);
    const confirmSpy = vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockResolvedValue(true);

    const linkP = store.createLink(
      'doc-1',
      { recipientEmail: 'ravi@example.com', expiresInDays: 30, deleteAfterDeliveryDays: 7 },
      reloadSpy,
    );
    http.expectOne('/api/documents/doc-1/links').flush({
      id: 'link-2',
      documentId: 'doc-1',
      url: 'http://localhost:4100/d/token-xyz',
      recipientEmailMasked: 'r•••@e•••.com',
      codeEmailStatus: 'Queued',
      expiresAt: '2027-01-14T05:00:00Z',
      deleteAfterDeliveryDays: 7,
      endsAt: '2027-01-14T05:00:00Z',
      createdAt: '2026-12-15T05:00:30Z',
    });
    await linkP;
    http.expectOne('/api/jobs/j1/documents').flush(SAMPLE_JOB_DOCS);
    http.expectOne('/api/jobs/j1/photos').flush([]);
    expect(store.createdLink()?.url).toBe('http://localhost:4100/d/token-xyz');
    expect(reloadSpy).toHaveBeenCalled();

    const resendP = store.resendCode('link-1');
    http.expectOne('/api/document-links/link-1/resend-code').flush({
      linkId: 'link-1',
      recipientEmailMasked: 'r•••@e•••.com',
      codeEmailStatus: 'Queued',
    });
    await resendP;
    http.expectOne('/api/jobs/j1/documents').flush(SAMPLE_JOB_DOCS);
    http.expectOne('/api/jobs/j1/photos').flush([]);

    const comp = fixture.componentInstance as unknown as {
      confirmRevoke: (link: DocumentVersionDto['links'][number]) => Promise<void>;
    };
    const revokeP = comp.confirmRevoke(SAMPLE_VERSION.links[0]);
    await Promise.resolve();
    http.expectOne('/api/document-links/link-1').flush(null);
    await revokeP;
    http.expectOne('/api/jobs/j1/documents').flush(SAMPLE_JOB_DOCS);
    http.expectOne('/api/jobs/j1/photos').flush([]);
    expect(confirmSpy).toHaveBeenCalledOnce();
    http.verify();
  });
});

describe('JobDocumentsComponent past-due, pdfReady, and share channel', () => {
  it('hides actions for past-due links and shows preparing tag when pdfReady is false', () => {
    const reloadSpy = vi.fn();
    const { http } = setup([{ provide: JobDetailStore, useValue: { reload: reloadSpy } }]);
    const fixture = TestBed.createComponent(JobDocumentsComponent);
    fixture.componentRef.setInput('job', job());
    fixture.componentRef.setInput('canShare', true);
    fixture.detectChanges();
    http.expectOne('/api/jobs/j1/documents').flush({
      ...SAMPLE_JOB_DOCS,
      versions: [
        {
          ...SAMPLE_VERSION,
          pdfReady: false,
          links: [{ ...SAMPLE_VERSION.links[0], endsAt: '2020-01-01T00:00:00Z', endedAt: null, endReason: null }],
        },
      ],
    });
    http.expectOne('/api/jobs/j1/photos').flush([]);
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="pdf-preparing"]')).toBeTruthy();
    expect(el.querySelector('[data-testid="resend-access-code"]')).toBeNull();
    expect(el.querySelector('[data-testid="revoke-link"]')).toBeNull();
    http.verify();
  });

  it('records copy vs share channel distinctly on link shared telemetry', async () => {
    const reloadSpy = vi.fn();
    const { http, store } = mountDocuments(reloadSpy);
    const p = store.recordLinkShared({ linkId: 'link-1', channel: 'copy' });
    const req = http.expectOne('/api/document-links/link-1/shared');
    expect(req.request.body).toEqual({ channel: 'copy' });
    req.flush(null);
    await p;
    http.verify();
  });
});

describe('JobDocumentsComponent after an intake', () => {
  const LINK: CreatedDocumentLinkDto = {
    id: 'link-9',
    documentId: 'doc-1',
    url: 'https://garage.example/d/token',
    recipientEmailMasked: '+91 •••••• 1111',
    codeEmailStatus: 'Queued',
    expiresAt: '2027-01-14T05:00:00Z',
    deleteAfterDeliveryDays: 7,
    endsAt: '2027-01-14T05:00:00Z',
    createdAt: '2026-12-15T05:00:30Z',
    linkSentByWhatsApp: true,
  };

  afterEach(() => Reflect.deleteProperty(navigator, 'share'));

  async function finishIntake(customerEmail: string | null) {
    const share = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'share', { value: share, configurable: true });
    const { http } = setup([
      { provide: JobDetailStore, useValue: { reload: vi.fn(), canEditCustomer: () => true } },
    ]);
    const fixture = TestBed.createComponent(JobDocumentsComponent);
    fixture.componentRef.setInput('job', job({ customerEmail }));
    fixture.componentRef.setInput('canShare', true);
    fixture.componentRef.setInput('afterIntake', true);
    fixture.detectChanges();
    http.expectOne('/api/jobs/j1/documents').flush({ ...SAMPLE_JOB_DOCS, versions: [] });
    http.expectOne('/api/jobs/j1/photos').flush([]);
    fixture.detectChanges();
    http.expectOne({ method: 'POST', url: '/api/jobs/j1/documents' }).flush({ ...SAMPLE_VERSION, links: [] });
    await settle();
    reloadLists(http);
    const linkRequest = http.expectOne('/api/documents/doc-1/links');
    return { http, fixture, linkRequest, share, el: fixture.nativeElement as HTMLElement };
  }

  const settle = () => new Promise((resolve) => setTimeout(resolve));

  function reloadLists(http: HttpTestingController): void {
    http.match({ method: 'GET', url: '/api/jobs/j1/documents' })
      .filter((request) => !request.cancelled)
      .forEach((request) => request.flush({ ...SAMPLE_JOB_DOCS, versions: [{ ...SAMPLE_VERSION, links: [] }] }));
    http.match({ method: 'GET', url: '/api/jobs/j1/photos' })
      .filter((request) => !request.cancelled)
      .forEach((request) => request.flush([]));
  }

  it('sends the code and the link without a press, and does not open the share sheet', async () => {
    const { http, fixture, linkRequest, share, el } = await finishIntake('ravi@example.com');
    expect(linkRequest.request.body).toMatchObject({ recipientEmail: 'ravi@example.com', saveEmailToCustomer: false });
    linkRequest.flush(LINK);
    await settle();
    reloadLists(http);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="code-email-notice"]')?.textContent).toContain('documents.linkAndCodeByWhatsApp');
    expect(share).not.toHaveBeenCalled();
    http.verify();
  });

  it('asks for an email, without an error, when WhatsApp cannot reach a customer who has none', async () => {
    const { http, fixture, linkRequest, el } = await finishIntake(null);
    expect(linkRequest.request.body).toMatchObject({ recipientEmail: null });
    linkRequest.flush({ status: 400, code: 'DocumentLink.EmailRequired' }, { status: 400, statusText: 'Bad Request' });
    await settle();
    reloadLists(http);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="share-recipient-email"]')).not.toBeNull();
    expect(el.textContent).not.toContain('errors.');
    http.verify();
  });
});
