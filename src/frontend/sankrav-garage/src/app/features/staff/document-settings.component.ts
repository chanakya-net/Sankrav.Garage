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

const MIN_DAYS = 1;
const MAX_DAYS = 60;

function wholeNumber(control: AbstractControl<number | null>): ValidationErrors | null {
  return control.value === null || Number.isInteger(control.value) ? null : { integer: true };
}

/** Owner-only defaults for shared document link lifetimes and post-delivery deletion. */
@Component({
  selector: 'app-document-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, IbButtonDirective, IbCardComponent, IbErrorBannerComponent],
  templateUrl: './document-settings.component.html',
})
export class DocumentSettingsComponent {
  protected readonly store = inject(StaffStore);

  protected readonly maxDays = MAX_DAYS;
  protected readonly form = new FormGroup({
    linkDefaultDays: new FormControl<number | null>(30, [
      Validators.required,
      wholeNumber,
      Validators.min(MIN_DAYS),
      Validators.max(MAX_DAYS),
    ]),
    deleteAfterDeliveryDefault: new FormControl<boolean>(true, { nonNullable: true }),
    deleteAfterDeliveryDays: new FormControl<number | null>(7, [
      Validators.required,
      wholeNumber,
      Validators.min(MIN_DAYS),
      Validators.max(MAX_DAYS),
    ]),
  });

  constructor() {
    effect(() => {
      const settings = this.store.documentSettings();
      if (settings) {
        untracked(() =>
          this.form.reset({
            linkDefaultDays: settings.linkDefaultDays,
            deleteAfterDeliveryDefault: settings.deleteAfterDeliveryDefault,
            deleteAfterDeliveryDays: settings.deleteAfterDeliveryDays,
          }),
        );
      }
    });
  }

  protected save(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const { linkDefaultDays, deleteAfterDeliveryDefault, deleteAfterDeliveryDays } = this.form.getRawValue();
    if (linkDefaultDays === null || deleteAfterDeliveryDays === null) {
      return;
    }
    this.store.saveDocumentSettings({
      linkDefaultDays,
      deleteAfterDeliveryDefault,
      deleteAfterDeliveryDays,
    });
  }
}
