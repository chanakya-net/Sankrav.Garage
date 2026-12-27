import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideArrowLeft, LucideCheck } from '@lucide/angular';
import {
  IbButtonDirective,
  IbErrorBannerComponent,
  IbPageHeaderComponent,
} from '@sankrav.garage/ui';
import { EMPTY_INTAKE_FORM } from '../../../core/jobs/intake-draft.storage';
import { PlateComponent } from '../../../shared/plate.component';
import { JobPhotosComponent } from '../detail/job-photos.component';
import { CustomerPickerComponent } from './customer-picker.component';
import { IntakeFieldsComponent } from './intake-fields.component';
import { createIntakeForm, readIntakeForm } from './intake-form';
import { JobIntakeStore } from './job-intake.store';

/** One-handed intake: pick customer and vehicle, record what the car arrived with, open the job. */
@Component({
  selector: 'app-job-intake',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    RouterLink,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    PlateComponent,
    IbPageHeaderComponent,
    CustomerPickerComponent,
    JobPhotosComponent,
    IntakeFieldsComponent,
    LucideArrowLeft,
    LucideCheck,
  ],
  templateUrl: './job-intake.component.html',
  providers: [JobIntakeStore],
})
export class JobIntakeComponent {
  protected readonly steps = ['intake.stepCustomer', 'intake.stepIntake', 'jobs.detail.tabs.photos', 'intake.roughEstimate'];
  protected readonly store = inject(JobIntakeStore);
  protected readonly form = createIntakeForm(this.store.form());

  constructor() {
    this.store.formChanged(this.form.valueChanges.pipe(map(() => readIntakeForm(this.form))));
  }

  protected stepIndex(): number {
    if (!this.store.hasVehicle()) return 0;
    return this.store.step() === 'details' ? 1 : this.store.step() === 'photos' ? 2 : 3;
  }

  protected stepBarClass(index: number): string {
    const current = this.stepIndex();
    if (current > index) return 'h-1.5 rounded-full bg-[var(--ib-success)]';
    if (current === index) return 'h-1.5 rounded-full bg-[var(--ib-primary)]';
    return 'h-1.5 rounded-full bg-[var(--ib-surface-3)]';
  }

  protected stepBadgeClass(index: number): string {
    const base = 'flex h-7 w-7 shrink-0 items-center justify-center rounded-full text-xs font-bold tabular-nums';
    const current = this.stepIndex();
    if (current > index) return `${base} bg-[var(--ib-success)] text-white`;
    if (current === index) return `${base} bg-[var(--ib-primary)] text-[var(--ib-primary-fg)]`;
    return `${base} bg-[var(--ib-surface-2)] text-[var(--ib-muted)]`;
  }

  protected stepLabelClass(index: number): string {
    const current = this.stepIndex();
    if (current === index) return 'min-w-0 break-words font-bold text-[var(--ib-ink)]';
    if (current > index) return 'min-w-0 break-words text-[var(--ib-ink-2)]';
    return 'min-w-0 break-words font-medium text-[var(--ib-muted)]';
  }

  protected startOver(): void {
    if (this.store.startOver()) this.form.reset(EMPTY_INTAKE_FORM, { emitEvent: false });
  }
}
