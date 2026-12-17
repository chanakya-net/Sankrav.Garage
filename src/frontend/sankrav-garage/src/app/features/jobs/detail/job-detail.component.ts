import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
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
import { JobDocumentsComponent } from './job-documents.component';
import { JobHistoryComponent } from './job-history.component';
import { JobIntakeSummaryComponent } from './job-intake-summary.component';
import { JobNotesComponent } from './job-notes.component';
import { JobPhotosComponent } from './job-photos.component';
import { JobWorkComponent } from './job-work.component';
import { OutboxService } from '../../../core/outbox/outbox.service';

type JobTab = 'intake' | 'work' | 'photos' | 'documents' | 'notes' | 'history';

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
    JobDocumentsComponent,
    JobHistoryComponent,
    JobIntakeSummaryComponent,
    JobNotesComponent,
    JobPhotosComponent,
    JobWorkComponent,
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

  private readonly router = inject(Router);
  private readonly outbox = inject(OutboxService);

  /** Bound from the `:id` route parameter. */
  readonly id = input.required<string>();
  /** `?photos=intake` right after a job opens: start on the photo prompts. */
  readonly photos = input<string | undefined>();

  protected readonly guidedPhotos = linkedSignal(() => this.photos() === 'intake');
  /** Opens on Photos when the intake prompts start; dropping the query parameter afterwards keeps the tab. */
  protected readonly tab = linkedSignal<string | undefined, JobTab>({
    source: this.photos,
    computation: (photos, previous) => (photos === 'intake' ? 'photos' : (previous?.value ?? 'intake')),
  });
  /** Photos of this job still on the phone, including those being prepared (notes show in the Notes tab). */
  protected readonly waitingHere = computed(
    () =>
      this.outbox.forJob(this.id()).filter((item) => item.kind === 'photo').length +
      this.outbox.preparing().filter((p) => p.jobId === this.id()).length,
  );
  protected readonly editForm = createIntakeForm();
  protected readonly toneFor = statusTone;
  protected readonly hasDelay = hasDelay;
  protected readonly tabOptions = computed<readonly IbSegmentedOption<JobTab>[]>(() => {
    this.localization.currentLanguage();
    const waiting = this.waitingHere();
    return (['intake', 'work', 'photos', 'documents', 'notes', 'history'] as const).map((value) => ({
      value,
      label:
        value === 'photos' && waiting > 0
          ? this.transloco.translate('jobs.detail.tabs.photosWaiting', { count: waiting })
          : this.transloco.translate(`jobs.detail.tabs.${value}`),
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

  protected endPhotoGuide(): void {
    this.guidedPhotos.set(false);
    void this.router.navigate([], { queryParams: { photos: null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected saveIntake(): void {
    this.store.submit({ kind: 'intake', form: readIntakeForm(this.editForm) });
  }
}
