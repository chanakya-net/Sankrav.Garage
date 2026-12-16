import { ChangeDetectionStrategy, Component, effect, inject, untracked } from '@angular/core';
import {
  type AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  type ValidationErrors,
  Validators,
} from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbButtonDirective, IbCardComponent, IbErrorBannerComponent } from '@sankrav.garage/ui';
import { StaffStore } from './staff.store';

/** Matches Workshop.MaxJobAgeingDays on the server. */
const MAX_AGEING_DAYS = 365;

/** The API takes whole days; 3.5 would fail as a bad request. */
function wholeNumber(control: AbstractControl<number | null>): ValidationErrors | null {
  return control.value === null || Number.isInteger(control.value) ? null : { integer: true };
}

/** The number of days a job may stay open before managers see the ageing alert. */
@Component({
  selector: 'app-ageing-setting',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, IbButtonDirective, IbCardComponent, IbErrorBannerComponent],
  templateUrl: './ageing-setting.component.html',
})
export class AgeingSettingComponent {
  protected readonly store = inject(StaffStore);

  protected readonly maxDays = MAX_AGEING_DAYS;
  protected readonly days = new FormControl<number | null>(null, [
    Validators.required,
    wholeNumber,
    Validators.min(1),
    Validators.max(MAX_AGEING_DAYS),
  ]);
  /** The form group makes Angular handle the submit; a bare form would reload the page. */
  protected readonly form = new FormGroup({ days: this.days });

  constructor() {
    // Show what the server holds whenever the profile loads or a save comes back.
    effect(() => {
      const days = this.store.workshop()?.jobAgeingDays ?? null;
      untracked(() => this.days.reset(days));
    });
  }

  protected save(): void {
    const days = this.days.value;
    if (days === null || this.days.invalid) {
      this.days.markAsTouched();
      return;
    }
    this.store.saveAgeing(days);
  }
}
