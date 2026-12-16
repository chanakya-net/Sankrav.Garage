import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideArrowLeft,
  LucideCalendarClock,
  LucidePackage,
  LucidePencil,
  LucidePhone,
  LucideSave,
  LucideUserRound,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbErrorBannerComponent,
  IbSegmentedControlComponent,
  type IbSegmentedOption,
} from '@sankrav.garage/ui';
import { LocalizationService } from '../../../core/i18n/localization.service';
import {
  formFromJob,
  formatCalendarDate,
  formatWorkshopShort,
  formatWorkshopTime,
  hasDelay,
  statusTone,
} from '../../../core/jobs/job-presentation';
import { PlateComponent } from '../../../shared/plate.component';
import { IntakeFieldsComponent } from '../intake/intake-fields.component';
import { createIntakeForm, readIntakeForm } from '../intake/intake-form';
import { JobActionsComponent } from './job-actions.component';
import { JobConflictDialogComponent } from './job-conflict-dialog.component';
import { JobDetailStore } from './job-detail.store';
import { JobHistoryComponent } from './job-history.component';
import { JobIntakeSummaryComponent } from './job-intake-summary.component';
import { JobNotesComponent } from './job-notes.component';

type JobTab = 'intake' | 'notes' | 'history';

@Component({
  selector: 'app-job-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    IbSegmentedControlComponent,
    PlateComponent,
    IntakeFieldsComponent,
    JobActionsComponent,
    JobConflictDialogComponent,
    JobHistoryComponent,
    JobIntakeSummaryComponent,
    JobNotesComponent,
    LucideArrowLeft,
    LucideCalendarClock,
    LucidePackage,
    LucidePencil,
    LucidePhone,
    LucideUserRound,
    LucideSave,
  ],
  templateUrl: './job-detail.component.html',
  providers: [JobDetailStore],
})
export class JobDetailComponent {
  protected readonly store = inject(JobDetailStore);
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);

  /** Bound from the `:id` route parameter. */
  readonly id = input.required<string>();

  protected readonly tab = signal<JobTab>('intake');
  protected readonly editForm = createIntakeForm();
  protected readonly toneFor = statusTone;
  protected readonly hasDelay = hasDelay;
  protected readonly tabOptions = computed<readonly IbSegmentedOption<JobTab>[]>(() => {
    this.localization.currentLanguage();
    return (['intake', 'notes', 'history'] as const).map((value) => ({
      value,
      label: this.transloco.translate(`jobs.detail.tabs.${value}`),
    }));
  });

  constructor() {
    this.store.load(this.id);
  }

  protected timeLabel(value: string | null | undefined): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.store.job()?.timeZone ?? 'UTC');
  }

  protected shortTimeLabel(value: string): string {
    return formatWorkshopShort(value, this.localization.currentLanguage(), this.store.job()?.timeZone ?? 'UTC');
  }

  /** Digits and a leading plus only, so the phone app dials what was typed. */
  protected phoneLink(phone: string): string {
    return phone.replace(/[^\d+]/g, '');
  }

  protected dateLabel(value: string | null | undefined): string {
    return formatCalendarDate(value, this.localization.currentLanguage());
  }

  protected startEdit(): void {
    const job = this.store.job();
    if (job) {
      this.editForm.reset(formFromJob(job));
      this.store.startEditing();
    }
  }

  protected saveIntake(): void {
    this.store.submit({ kind: 'intake', form: readIntakeForm(this.editForm) });
  }
}
