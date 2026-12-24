import { ChangeDetectionStrategy, Component, effect, inject, input, output, untracked } from '@angular/core';
import {
  type AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  type ValidationErrors,
  Validators,
} from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideSearch } from '@lucide/angular';
import { IbButtonDirective, IbErrorBannerComponent } from '@sankrav.garage/ui';
import type { CustomerDto } from '../../../core/api/jobs.contracts';
import { PlateComponent } from '../../../shared/plate.component';
import { CustomerEditStore } from './customer-edit.store';
import { MessagesConsentComponent } from './messages-consent.component';

/** Matches Customer.NameMaxLength and Customer.EmailMaxLength on the server. */
const NAME_MAX_LENGTH = 160;
const EMAIL_MAX_LENGTH = 254;

function notBlank(control: AbstractControl<string>): ValidationErrors | null {
  return control.value.trim() ? null : { required: true };
}

function optionalEmail(control: AbstractControl<string>): ValidationErrors | null {
  return control.value.trim() ? Validators.email(control) : null;
}

/** Edit screen for one customer; the work and its state live in {@link CustomerEditStore}. */
@Component({
  selector: 'app-customer-edit',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    LucideSearch,
    PlateComponent,
    MessagesConsentComponent,
  ],
  templateUrl: './customer-edit.component.html',
  providers: [CustomerEditStore],
})
export class CustomerEditComponent {
  protected readonly store = inject(CustomerEditStore);

  readonly customer = input.required<CustomerDto>();
  /** The job card supplies a dialog title and only edits the contact. */
  readonly contactOnly = input(false);
  readonly saved = output<CustomerDto>();
  readonly moved = output<void>();
  readonly closed = output<void>();

  protected readonly form = new FormGroup({
    name: new FormControl('', { nonNullable: true, validators: [notBlank, Validators.maxLength(NAME_MAX_LENGTH)] }),
    phone: new FormControl('', { nonNullable: true, validators: [notBlank, Validators.maxLength(32)] }),
    email: new FormControl('', {
      nonNullable: true,
      validators: [optionalEmail, Validators.maxLength(EMAIL_MAX_LENGTH)],
    }),
    messagesAllowed: new FormControl(true, { nonNullable: true }),
  });

  constructor() {
    effect(() => {
      const customer = this.customer();
      untracked(() => this.form.reset({
        name: customer.name,
        phone: customer.phone,
        email: customer.email ?? '',
        // Never asked is shown as on; it becomes an answer only when staff save the form.
        messagesAllowed: customer.messagesAllowed ?? true,
      }));
    });
  }

  protected async save(): Promise<void> {
    if (this.form.invalid || this.store.busy()) {
      this.form.markAllAsTouched();
      return;
    }
    const { name, phone, email, messagesAllowed } = this.form.getRawValue();
    const updated = await this.store.save(this.customer(), {
      name: name.trim(),
      phone: phone.trim(),
      email: email.trim() || null,
      messagesAllowed,
    });
    if (updated) {
      this.saved.emit(updated);
    }
  }

  protected onQuery(event: Event): void {
    this.store.findOwners({ term: (event.target as HTMLInputElement).value, currentOwnerId: this.customer().id });
  }

  protected async moveTo(owner: CustomerDto): Promise<void> {
    if (await this.store.moveTo(owner)) {
      this.moved.emit();
    }
  }
}
