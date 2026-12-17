import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { formatRupees } from '../../../core/money/money';
import { JobWorkStore } from './job-work.store';

/** The same bounds as CompletionBuilder.DifferenceReasonMinLength/MaxLength on the server. */
export const DIFFERENCE_REASON_MIN = 3;
export const DIFFERENCE_REASON_MAX = 500;

/**
 * Completion and delivery. The completion summary is frozen from what was used; when it differs from what the
 * customer approved, a reason is required. Delivery preserves the bill number on the saved summary.
 */
@Component({
  selector: 'app-job-work-handover',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, TranslocoPipe, IbButtonDirective],
  templateUrl: './job-work-handover.component.html',
})
export class JobWorkHandoverComponent {
  protected readonly store = inject(JobWorkStore);
  protected readonly formatRupees = formatRupees;
  protected readonly differenceReason = signal('');
  protected readonly billNumber = signal('');
  protected readonly differenceReasonMax = DIFFERENCE_REASON_MAX;

  constructor() {
    // What was typed for one job never carries over to the next one opened in the same tab.
    effect(() => {
      this.store.jobId();
      this.store.workComplete();
      untracked(() => {
        this.differenceReason.set('');
        this.billNumber.set('');
      });
    });
  }

  protected readonly differs = computed(() => {
    const work = this.store.work();
    return work !== null && work.actualTotalPaise !== null && work.actualTotalPaise !== work.approvedTotalPaise;
  });
  protected readonly canComplete = computed(() => {
    const work = this.store.work();
    return (
      work !== null &&
      !this.store.workComplete() &&
      work.permissions.canCompleteAndDeliver &&
      work.workStatus !== 'Delivered' &&
      work.workStatus !== 'Cancelled' &&
      work.approvalState !== 'WaitingForApproval'
    );
  });

  /** A difference from the approved amount needs a reason the server accepts (3 to 500 characters). */
  protected readonly reasonMissing = computed(() => {
    const length = this.differenceReason().trim().length;
    return this.differs() && (length < DIFFERENCE_REASON_MIN || length > DIFFERENCE_REASON_MAX);
  });

  protected complete(): void {
    void this.store.complete(this.differenceReason().trim() || null, this.billNumber().trim() || null);
  }

  protected deliver(): void {
    void this.store.deliver();
  }
}
