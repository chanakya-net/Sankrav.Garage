import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { IbButtonDirective, IbDialogComponent, IbTagComponent } from '@sankrav.garage/ui';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { isClosedStatus } from '../../../core/jobs/job-presentation';
import { COMPARED_FIELDS, type ComparedField, JobFieldFormatter, rawJobField } from './job-field-format';

interface ConflictRow {
  readonly field: ComparedField;
  readonly label: string;
  readonly mine: string;
  readonly theirs: string;
  readonly differs: boolean;
}

/** Someone saved first: show the person's unsaved edit and the server's current job side by side. Never overwrite silently. */
@Component({
  selector: 'app-job-conflict-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbButtonDirective, IbDialogComponent, IbTagComponent],
  templateUrl: './job-conflict-dialog.component.html',
})
export class JobConflictDialogComponent {
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);

  readonly open = input(false);
  readonly busy = input(false);
  /** The person's unsaved edit applied to the version they were looking at. */
  readonly mine = input<JobDetailDto | null>(null);
  /** The server's current job from the 409 reply. */
  readonly theirs = input<JobDetailDto | null>(null);

  readonly keepTheirs = output<void>();
  /** A job someone closed meanwhile cannot take the edit, so only "keep theirs" is offered. */
  protected readonly canApplyMine = computed(() => {
    const theirs = this.theirs();
    return theirs !== null && theirs.workStatus !== 'WorkComplete' && !isClosedStatus(theirs.workStatus);
  });
  readonly applyMine = output<void>();

  protected rowClass(differs: boolean): string {
    const base = 'grid min-w-0 gap-1 rounded-[var(--ib-radius-md)] border p-2';
    return differs ? `${base} border-[var(--ib-warn-border)] bg-[var(--ib-warn-bg)]` : `${base} border-[var(--ib-border)]`;
  }

  protected readonly rows = computed<readonly ConflictRow[]>(() => {
    const mine = this.mine();
    const theirs = this.theirs();
    if (!mine || !theirs) {
      return [];
    }
    const format = new JobFieldFormatter(this.transloco, this.localization.currentLanguage());
    return COMPARED_FIELDS.map((field) => {
      const mineRaw = rawJobField(mine, field);
      const theirsRaw = rawJobField(theirs, field);
      return {
        field,
        label: format.label(field),
        mine: format.value(field, mineRaw),
        theirs: format.value(field, theirsRaw),
        differs: (mineRaw ?? '') !== (theirsRaw ?? ''),
      };
    });
  });
}
