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
    IntakeFieldsComponent,
    LucideArrowLeft,
    LucideCheck,
  ],
  templateUrl: './job-intake.component.html',
  providers: [JobIntakeStore],
})
export class JobIntakeComponent {
  protected readonly store = inject(JobIntakeStore);
  protected readonly form = createIntakeForm(this.store.form());

  constructor() {
    this.store.formChanged(this.form.valueChanges.pipe(map(() => readIntakeForm(this.form))));
  }

  protected stepClass(active: boolean): string {
    const base = 'border-t-4 pt-2 break-words';
    return active
      ? `${base} border-[var(--ib-primary)] text-[var(--ib-ink)]`
      : `${base} border-[var(--ib-surface-3)] text-[var(--ib-muted)]`;
  }

  protected startOver(): void {
    this.store.startOver();
    this.form.reset(EMPTY_INTAKE_FORM, { emitEvent: false });
  }
}
