import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideAlertCircle } from '@lucide/angular';
import { isOdometerBelowLastVisit } from '../../../core/jobs/job-presentation';
import { FuelGaugeComponent } from './fuel-gauge.component';
import type { IntakeFormGroup } from './intake-form';

/** Intake fields shared by the open-job screen and the job page's intake edit. */
@Component({
  selector: 'app-intake-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, FuelGaugeComponent, LucideAlertCircle],
  templateUrl: './intake-fields.component.html',
})
export class IntakeFieldsComponent {
  readonly form = input.required<IntakeFormGroup>();
  readonly lastOdometerKm = input<number | null>(null);
  readonly idPrefix = input('intake');

  protected readonly textFields = [
    { control: 'complaint', label: 'intake.complaint' },
    { control: 'requestedWork', label: 'intake.requestedWork' },
    { control: 'belongings', label: 'intake.belongings' },
    { control: 'existingDamage', label: 'intake.existingDamage' },
  ] as const;

  protected odometerBelowLastVisit(): boolean {
    return isOdometerBelowLastVisit(this.form().controls.odometerKm.value, this.lastOdometerKm());
  }

  protected keepDigits(): void {
    const control = this.form().controls.odometerKm;
    const digits = control.value.replace(/\D/g, '');
    if (digits !== control.value) {
      control.setValue(digits);
    }
  }

  protected setFuel(step: number | null): void {
    const control = this.form().controls.fuelLevel;
    control.setValue(step);
    control.markAsDirty();
  }
}
