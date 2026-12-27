import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbButtonDirective, IbTagComponent, type IbTagTone } from '@sankrav.garage/ui';
import type {
  ApprovalLineDecision,
  ApprovalMethod,
  ApprovalRequestDto,
  ApprovalRequestStatus,
  EstimateSummaryDto,
} from '../../../core/api/work.contracts';
import { formatRupees } from '../../../core/money/money';
import { JobWorkStore, estimateAskedLines } from './job-work.store';

/** Matches Approval.NoteMaxLength on the server; used for each item note and the evidence note. */
export const ITEM_NOTE_MAX = 200;

const REQUEST_TONES: Record<ApprovalRequestStatus, IbTagTone> = {
  Sent: 'neutral',
  Opened: 'neutral',
  Approved: 'success',
  Declined: 'danger',
  PartlyApproved: 'warn',
  Expired: 'warn',
  Replaced: 'neutral',
  Cancelled: 'neutral',
  Locked: 'danger',
};

type StaffMethod = Exclude<ApprovalMethod, 'OnlineLink'>;

/**
 * Estimates and approvals. Each estimate is a frozen version; the customer answers the latest one, online through the
 * emailed link or to an adviser by phone, in person or by message. The link never shows here: only the customer's
 * email receives it.
 */
@Component({
  selector: 'app-job-work-approvals',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, TranslocoPipe, IbButtonDirective, IbTagComponent],
  templateUrl: './job-work-approvals.component.html',
})
export class JobWorkApprovalsComponent {
  protected readonly store = inject(JobWorkStore);
  protected readonly formatRupees = formatRupees;
  protected readonly methods: readonly StaffMethod[] = ['Phone', 'InPerson', 'Message'];

  protected readonly recording = signal(false);
  protected readonly approvedBy = signal('');
  protected readonly method = signal<StaffMethod>('Phone');
  protected readonly evidence = signal('');
  protected readonly choices = signal<Record<string, ApprovalLineDecision>>({});
  protected readonly notes = signal<Record<string, string>>({});
  protected readonly noteMax = ITEM_NOTE_MAX;

  /** The latest estimate can be answered only while it has lines waiting and no answer yet. */
  protected readonly answerable = computed(() => {
    const latest = this.store.latestEstimate();
    return !this.store.workComplete() && latest !== null && latest.decision === null && latest.needsApprovalCount > 0 ? latest : null;
  });
  /**
   * The lines the latest estimate asked about, by the IDs frozen with it, so a recorded answer covers exactly what the
   * customer was shown. Empty when the lines moved on since it was made (one removed, added, changed or no longer
   * waiting): then an answer would not match the job, so a new estimate comes first.
   */
  protected readonly askedLines = computed(() => estimateAskedLines(this.store.work()) ?? []);
  protected readonly canSaveRecord = computed(
    () =>
      this.approvedBy().trim() !== '' &&
      this.askedLines().length > 0 &&
      this.askedLines().every((l) => this.choices()[l.id] !== undefined),
  );
  /**
   * An open request already asks the customer about the estimate that can be answered now. An open request for an
   * older version does not count: sending the newer one replaces it (the server marks it Replaced), so a mechanic who
   * cannot cancel someone else's request is never stuck behind it.
   */
  protected readonly openForAnswerable = computed(() => {
    const open = this.store.work()?.openRequest;
    const estimate = this.answerable();
    return !!open && !!estimate && open.documentId === estimate.documentId;
  });
  /**
   * What a recorded answer would be about: the job, the estimate that can be answered and whether its lines still
   * match the job. When any of these changes, a half-filled record form belongs to something else and is cleared.
   */
  private readonly recordTarget = computed(
    () => `${this.store.jobId()}|${this.answerable()?.documentId ?? ''}|${this.askedLines().length > 0}`,
  );

  constructor() {
    // Choices armed for v1 must never reappear against v2 (or another job) when the form opens again.
    effect(() => {
      this.recordTarget();
      untracked(() => this.resetRecording(false));
    });
  }

  /** Why the approval link cannot be sent now, or null when it can (or the person may not send at all). */
  protected readonly sendBlockedReason = computed<string | null>(() => {
    const work = this.store.work();
    if (!work?.permissions.canSendForApproval || this.openForAnswerable()) {
      return null;
    }
    if (!work.customerHasEmail && !work.customerGetsWhatsApp) {
      return 'work.noEmailForApproval';
    }
    return work.customerPhoneUsable ? null : 'work.noPhoneForApproval';
  });
  /** A link that expired or locked is sent again from its own row, so the send button steps aside. */
  protected readonly resendCovers = computed(() => {
    const latest = this.requestHistory()[0];
    return !!latest && this.canResendRequest(latest);
  });

  /** Every request for this job, newest first; the open one is always among them. */
  protected readonly requestHistory = computed(() => {
    const work = this.store.work();
    if (!work) {
      return [];
    }
    const open = work.openRequest;
    return open && !work.requests.some((r) => r.id === open.id) ? [open, ...work.requests] : work.requests;
  });

  /** The approval link can be emailed now for the latest estimate. */
  protected readonly canSendNow = computed(() => {
    const work = this.store.work();
    return (
      !!work?.permissions.canSendForApproval &&
      !this.openForAnswerable() &&
      this.sendBlockedReason() === null &&
      this.askedLines().length > 0 &&
      !this.resendCovers()
    );
  });

  /**
   * A request can be sent again only for the estimate the customer can answer now, while that estimate still matches
   * the job and the link can be sent; the server refuses to resend a superseded version.
   */
  protected canResendRequest(request: ApprovalRequestDto): boolean {
    const work = this.store.work();
    const contactOk = !!work && (work.customerHasEmail || work.customerGetsWhatsApp) && work.customerPhoneUsable;
    return (
      request.canResend &&
      !!work?.permissions.canSendForApproval &&
      contactOk &&
      !this.store.estimateOutOfDate() &&
      this.askedLines().length > 0 &&
      this.answerable()?.documentId === request.documentId
    );
  }

  protected requestTone(status: ApprovalRequestStatus): IbTagTone {
    return REQUEST_TONES[status];
  }

  protected setNote(lineId: string, note: string): void {
    this.notes.update((current) => ({ ...current, [lineId]: note }));
  }

  protected choose(lineId: string, decision: ApprovalLineDecision): void {
    this.choices.update((current) => ({ ...current, [lineId]: decision }));
  }

  protected startRecording(): void {
    this.resetRecording(true);
  }

  private resetRecording(open: boolean): void {
    this.recording.set(open);
    this.approvedBy.set('');
    this.method.set('Phone');
    this.evidence.set('');
    this.choices.set({});
    this.notes.set({});
  }

  protected async saveRecord(estimate: EstimateSummaryDto): Promise<void> {
    if (!this.canSaveRecord()) {
      return;
    }
    const ok = await this.store.recordApproval(estimate.documentId, {
      approvedByName: this.approvedBy().trim(),
      method: this.method(),
      evidenceNote: this.evidence().trim() || null,
      items: this.askedLines().map((l) => ({
        jobLineId: l.id,
        decision: this.choices()[l.id],
        note: this.notes()[l.id]?.trim() || null,
      })),
    });
    if (ok) {
      this.recording.set(false);
    }
  }
}
