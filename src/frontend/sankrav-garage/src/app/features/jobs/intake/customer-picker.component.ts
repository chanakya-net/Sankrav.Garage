import { ChangeDetectionStrategy, Component, inject, output } from '@angular/core';
import {
  type AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  type ValidationErrors,
  Validators,
} from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucidePencil, LucidePlus, LucideSearch, LucideUserPlus } from '@lucide/angular';
import { IbButtonDirective, IbErrorBannerComponent } from '@sankrav.garage/ui';
import type { CreateCustomerRequest, CustomerDto, VehicleDto } from '../../../core/api/jobs.contracts';
import { PlateComponent } from '../../../shared/plate.component';
import { CustomerEditComponent } from './customer-edit.component';
import { CustomerPickerStore } from './customer-picker.store';
import { MessagesConsentComponent } from './messages-consent.component';
import { UppercaseInputDirective } from '../../../shared/uppercase-input.directive';

export interface PickedCustomerVehicle {
  readonly customer: CustomerDto;
  readonly vehicle: VehicleDto;
}

/** Matches Customer.NameMaxLength and Customer.EmailMaxLength on the server. */
const NAME_MAX_LENGTH = 160;
const EMAIL_MAX_LENGTH = 254;

/** Optional email validator: empty is valid, non-empty must look like an email. */
function optionalEmail(control: AbstractControl<string>): ValidationErrors | null {
  const value = control.value.trim();
  if (!value) {
    return null;
  }
  return Validators.email(control);
}

/** Required, and spaces alone do not count. */
function notBlank(control: AbstractControl<string>): ValidationErrors | null {
  return control.value.trim() ? null : { required: true };
}

/** Step 1 of intake: find or add the customer and vehicle. Shared-phone customers are never merged. */
@Component({
  selector: 'app-customer-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    LucidePencil,
    LucidePlus,
    LucideSearch,
    LucideUserPlus,
    PlateComponent,
    UppercaseInputDirective,
    CustomerEditComponent,
    MessagesConsentComponent,
  ],
  templateUrl: './customer-picker.component.html',
  providers: [CustomerPickerStore],
})
export class CustomerPickerComponent {
  protected readonly store = inject(CustomerPickerStore);

  readonly picked = output<PickedCustomerVehicle>();

  protected readonly customerForm = new FormGroup({
    name: new FormControl('', { nonNullable: true, validators: [notBlank, Validators.maxLength(NAME_MAX_LENGTH)] }),
    phone: new FormControl('', { nonNullable: true, validators: [notBlank, Validators.maxLength(32)] }),
    email: new FormControl('', {
      nonNullable: true,
      validators: [optionalEmail, Validators.maxLength(EMAIL_MAX_LENGTH)],
    }),
    messagesAllowed: new FormControl(true, { nonNullable: true }),
  });

  protected readonly vehicleForm = new FormGroup({
    registrationNumber: new FormControl('', {
      nonNullable: true,
      validators: [notBlank, Validators.maxLength(32)],
    }),
    makeModel: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(120)] }),
  });

  protected onQuery(event: Event): void {
    this.store.search((event.target as HTMLInputElement).value);
  }

  protected pick(customer: CustomerDto, vehicle: VehicleDto): void {
    this.picked.emit({ customer, vehicle });
  }

  protected startNewCustomer(): void {
    const typed = this.store.query().trim();
    const looksLikePhone = /^[+\d][\d\s-]{5,}$/.test(typed);
    this.customerForm.reset({
      name: looksLikePhone ? '' : typed,
      phone: looksLikePhone ? typed : '',
      email: '',
      messagesAllowed: true,
    });
    this.store.showNewCustomer();
  }

  protected startNewVehicle(customer: CustomerDto): void {
    this.vehicleForm.reset({ registrationNumber: '', makeModel: '' });
    this.store.showNewVehicle(customer);
  }

  protected useExisting(customer: CustomerDto): void {
    this.vehicleForm.reset({ registrationNumber: '', makeModel: '' });
    this.store.useExisting(customer);
  }

  protected async submitCustomer(): Promise<void> {
    if (this.customerForm.invalid) {
      this.customerForm.markAllAsTouched();
      return;
    }
    this.vehicleForm.reset({ registrationNumber: '', makeModel: '' });
    await this.store.submitCustomer(this.typedCustomer());
  }

  protected async createAnyway(): Promise<void> {
    this.vehicleForm.reset({ registrationNumber: '', makeModel: '' });
    await this.store.createAnyway(this.typedCustomer());
  }

  private typedCustomer(): CreateCustomerRequest {
    const { name, phone, email, messagesAllowed } = this.customerForm.getRawValue();
    return { name: name.trim(), phone: phone.trim(), email: email.trim() || null, messagesAllowed };
  }

  protected async submitVehicle(): Promise<void> {
    if (this.vehicleForm.invalid) {
      this.vehicleForm.markAllAsTouched();
      return;
    }
    const { registrationNumber, makeModel } = this.vehicleForm.getRawValue();
    const added = await this.store.addVehicle(
      registrationNumber.trim().toLocaleUpperCase('en-IN'),
      makeModel.trim() || null,
    );
    if (added) {
      this.picked.emit(added);
    }
  }
}
