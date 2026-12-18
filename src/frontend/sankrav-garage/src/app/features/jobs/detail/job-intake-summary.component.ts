import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideAlertCircle } from '@lucide/angular';
import { FUEL_LEVEL_MAX, type JobDetailDto } from '../../../core/api/jobs.contracts';
import { formatRupees } from '../../../core/money/money';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { COMPARED_FIELDS, JobFieldFormatter, rawJobField } from './job-field-format';

/** The handover date is shown with the job's key facts, so the intake list starts at the odometer. */
const INTAKE_FIELDS = COMPARED_FIELDS.filter(
  (field) => field !== 'workStatus' && field !== 'delayReason' && field !== 'assignee' && field !== 'expectedHandover',
);

const FUEL_STEPS = Array.from({ length: FUEL_LEVEL_MAX }, (_, index) => index + 1);

/** Read-only intake as recorded on the job. Fields left empty are listed once instead of row by row. */
@Component({
  selector: 'app-job-intake-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, LucideAlertCircle],
  templateUrl: './job-intake-summary.component.html',
})
export class JobIntakeSummaryComponent {
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);

  protected readonly rupees = formatRupees;
  readonly job = input.required<JobDetailDto>();

  protected readonly fuelSteps = FUEL_STEPS;
  protected readonly fuelLevel = computed(() => this.job().intake.fuelLevel);

  private readonly rows = computed(() => {
    const job = this.job();
    const format = new JobFieldFormatter(this.transloco, this.localization.currentLanguage());
    return INTAKE_FIELDS.map((field) => {
      const raw = rawJobField(job, field);
      return { field, raw, label: format.label(field), value: format.value(field, raw) };
    });
  });

  protected readonly recorded = computed(() => this.rows().filter((row) => row.raw !== null && row.raw.trim() !== ''));
  protected readonly missing = computed(() =>
    this.rows()
      .filter((row) => row.raw === null || row.raw.trim() === '')
      .map((row) => row.label)
      .join(', '),
  );

  protected readonly odometerBelowPrevious = computed(() => {
    const job = this.job();
    const reading = job.intake.odometerKm;
    return reading !== null && job.previousOdometerKm !== null && reading < job.previousOdometerKm;
  });
}
