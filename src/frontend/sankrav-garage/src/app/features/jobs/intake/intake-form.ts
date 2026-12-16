import { FormControl, FormGroup } from '@angular/forms';
import { EMPTY_INTAKE_FORM, type IntakeFormValue } from '../../../core/jobs/intake-draft.storage';

export type IntakeFormGroup = FormGroup<{
  odometerKm: FormControl<string>;
  fuelLevel: FormControl<number | null>;
  complaint: FormControl<string>;
  requestedWork: FormControl<string>;
  belongings: FormControl<string>;
  existingDamage: FormControl<string>;
  expectedHandover: FormControl<string>;
}>;

/** No intake field is required: only the customer and vehicle block opening a job. */
export function createIntakeForm(value: IntakeFormValue = EMPTY_INTAKE_FORM): IntakeFormGroup {
  return new FormGroup({
    odometerKm: new FormControl(value.odometerKm, { nonNullable: true }),
    fuelLevel: new FormControl<number | null>(value.fuelLevel),
    complaint: new FormControl(value.complaint, { nonNullable: true }),
    requestedWork: new FormControl(value.requestedWork, { nonNullable: true }),
    belongings: new FormControl(value.belongings, { nonNullable: true }),
    existingDamage: new FormControl(value.existingDamage, { nonNullable: true }),
    expectedHandover: new FormControl(value.expectedHandover, { nonNullable: true }),
  });
}

export function readIntakeForm(form: IntakeFormGroup): IntakeFormValue {
  return form.getRawValue();
}
