// Shared fixtures for the Work tab specs. Test-only: excluded from the app build.
import { TestBed } from '@angular/core/testing';
import type { ApprovalRequestDto, EstimateSummaryDto, JobLineDto, JobWorkDto } from '../../../core/api/work.contracts';
import { JobWorkComponent } from './job-work.component';
import { JobWorkStore } from './job-work.store';
import { setup } from '../jobs.testing';

export function line(overrides: Partial<JobLineDto> = {}): JobLineDto {
  return {
    id: 'l1',
    kind: 'Part',
    description: 'Brake pads',
    reasonNeeded: 'Worn to 2 mm',
    impactIfNotDone: 'Longer stopping distance',
    unit: 'set',
    plannedQuantity: '1',
    unitPricePaise: 180_000,
    plannedTotalPaise: 180_000,
    isPriced: true,
    usedQuantity: '0',
    status: 'NeedsApproval',
    need: 'NewLine',
    attention: 'None',
    decision: null,
    proposedBy: 'm1',
    proposedByName: 'Asha',
    favouriteId: null,
    entries: [],
    updatedAt: '2026-12-17T05:00:00Z',
    ...overrides,
  };
}

export function work(overrides: Partial<JobWorkDto> = {}): JobWorkDto {
  return {
    jobId: 'j1',
    jobNumber: '1042',
    revision: 3,
    workStatus: 'InProgress',
    approvalState: 'None',
    timeZone: 'Asia/Kolkata',
    permissions: {
      canEditLines: true,
      canSeePrices: true,
      canSetPrices: true,
      canSendForApproval: true,
      canRecordApproval: true,
      canCompleteAndDeliver: true,
      canEditCustomer: true,
    },
    customerHasEmail: true,
    customerGetsWhatsApp: false,
    customerPhoneUsable: true,
    plannedTotalPaise: 180_000,
    approvedTotalPaise: 0,
    actualTotalPaise: 0,
    lines: [line()],
    estimates: [],
    openRequest: null,
    requests: [],
    approvals: [],
    handover: {
      completedAt: null,
      deliveredAt: null,
      externalBillNumber: null,
      differenceReason: null,
      latestCompletionDocumentId: null,
      latestCompletionVersion: null,
      completionTotalPaise: null,
    },
    ...overrides,
  };
}


export const ESTIMATE: EstimateSummaryDto = {
  documentId: 'est-1',
  version: 1,
  totalPaise: 180_000,
  needsApprovalPaise: 180_000,
  needsApprovalCount: 1,
  decision: null,
  createdAt: '2026-12-17T05:10:00Z',
  createdByName: 'Asha',
  approvalLineIds: ['l1'],
};

export function request(overrides: Partial<ApprovalRequestDto> = {}): ApprovalRequestDto {
  return {
    id: 'ar1',
    documentId: 'est-1',
    estimateVersion: 1,
    status: 'Sent',
    recipientEmailMasked: 'r•••@g•••.com',
    emailStatus: 'Sent',
    sentAt: '2026-12-17T05:11:00Z',
    expiresAt: '2026-12-24T05:11:00Z',
    firstOpenedAt: null,
    failedIdentityChecks: 0,
    sentBy: 'm1',
    sentByName: 'Asha',
    senderChangedContact: false,
    canResend: true,
    canCancel: true,
    ...overrides,
  };
}

export const testId = (el: HTMLElement, id: string): HTMLElement | null => el.querySelector(`[data-testid="${id}"]`);

export async function mountWork(initial: JobWorkDto) {
  const { http } = setup();
  const fixture = TestBed.createComponent(JobWorkComponent);
  fixture.componentRef.setInput('jobId', 'j1');
  fixture.componentRef.setInput('jobRevision', initial.revision);
  fixture.detectChanges();
  http.expectOne('/api/jobs/j1/work').flush(initial);
  await vi.waitFor(() => http.expectOne('/api/favourites').flush([]));
  await fixture.whenStable();
  fixture.detectChanges();
  const store = fixture.debugElement.injector.get(JobWorkStore);
  const el = fixture.nativeElement as HTMLElement;
  return { http, fixture, store, el };
}
