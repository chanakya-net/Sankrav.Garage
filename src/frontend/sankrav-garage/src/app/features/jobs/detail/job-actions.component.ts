import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideBan } from '@lucide/angular';
import {
  IbButtonDirective,
  IbConfirmService,
  IbSelectComponent,
  type IbSelectOption,
} from '@sankrav.garage/ui';
import {
  JOB_DELAY_REASONS,
  type JobAssigneeDto,
  type JobDelayReason,
  type JobDetailDto,
  type JobWorkStatus,
} from '../../../core/api/jobs.contracts';
import { LocalizationService } from '../../../core/i18n/localization.service';
import type { JobChange } from './job-change';

const UNASSIGNED = '__unassigned__';

/** Status moves, delay reason and assignment. Every change carries the revision on screen. */
@Component({
  selector: 'app-job-actions',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbButtonDirective, IbSelectComponent, LucideBan],
  templateUrl: './job-actions.component.html',
})
export class JobActionsComponent {
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);
  private readonly confirm = inject(IbConfirmService);

  readonly job = input.required<JobDetailDto>();
  readonly assignees = input<readonly JobAssigneeDto[]>([]);
  readonly canAssign = input(false);
  readonly busy = input(false);
  readonly changeRequested = output<JobChange>();

  protected readonly unassigned = UNASSIGNED;
  protected readonly moves = computed(() => this.job().allowedStatuses.filter((s) => s !== this.job().workStatus));
  /** Moves that take the work forward or back; cancelling is kept apart so it is never the easy tap. */
  protected readonly forwardMoves = computed(() => this.moves().filter((s) => s !== 'Cancelled'));
  protected readonly canCancel = computed(() => this.moves().includes('Cancelled'));

  protected readonly delayOptions = computed<readonly IbSelectOption<JobDelayReason>[]>(() => {
    this.localization.currentLanguage();
    return JOB_DELAY_REASONS.map((reason) => ({
      value: reason,
      label: this.transloco.translate(`jobs.delay.${reason}`),
    }));
  });

  protected readonly assigneeOptions = computed<readonly IbSelectOption<string>[]>(() => {
    this.localization.currentLanguage();
    const current = this.job().assignee;
    const list = [...this.assignees()];
    if (current && !list.some((a) => a.memberId === current.memberId)) {
      list.push(current);
    }
    return [
      { value: UNASSIGNED, label: this.transloco.translate('jobs.unassigned') },
      ...list.map((a) => ({ value: a.memberId, label: `${a.displayName} (${this.transloco.translate(`roles.${a.role}`)})` })),
    ];
  });

  protected async move(status: JobWorkStatus): Promise<void> {
    if (status === 'Cancelled') {
      const confirmed = await this.confirm.confirm({
        title: this.transloco.translate('jobs.detail.confirmCancelTitle'),
        message: this.transloco.translate('jobs.detail.confirmCancelMessage', { number: this.job().jobNumber }),
        confirmLabel: this.transloco.translate('jobs.detail.confirmCancel'),
        cancelLabel: this.transloco.translate('jobs.detail.keepJob'),
        tone: 'danger',
        closeLabel: this.transloco.translate('app.close'),
      });
      if (!confirmed) {
        return;
      }
    }
    this.changeRequested.emit({ kind: 'status', status });
  }

  /** A delay reason sits next to the status; the detail page posts it with the latest status it has. */
  protected changeDelay(reason: JobDelayReason): void {
    this.changeRequested.emit({ kind: 'delay', delayReason: reason });
  }

  protected changeAssignee(value: string): void {
    this.changeRequested.emit({ kind: 'assignment', memberId: value === UNASSIGNED ? null : value });
  }
}
