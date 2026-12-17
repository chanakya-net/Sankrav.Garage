import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { type AbstractControl, FormControl, FormGroup, ReactiveFormsModule, type ValidationErrors, Validators } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbButtonDirective } from '@sankrav.garage/ui';
import type { FavouriteDto, JobLineDto, JobLineKind } from '../../../core/api/work.contracts';
import { formatRupees, isValidQuantity, parseRupees, rupeesInput } from '../../../core/money/money';
import type { LineDraft } from './job-work.store';

/** The same bounds as JobLine.ReasonMinLength/ReasonMaxLength on the server. */
export const REASON_MIN = 10;
export const REASON_MAX = 500;

/** Required text: whitespace alone does not count, as the server trims before checking. */
export function notBlank(control: AbstractControl<string>): ValidationErrors | null {
  return control.value.trim() === '' ? { blank: true } : null;
}

/** Empty is allowed while drafting; anything written must be 10 to 500 characters, so the customer gets a real answer. */
export function reasonLength(control: AbstractControl<string>): ValidationErrors | null {
  const length = control.value.trim().length;
  return length === 0 || (length >= REASON_MIN && length <= REASON_MAX) ? null : { reasonLength: { min: REASON_MIN, max: REASON_MAX } };
}

/**
 * Add or edit one line. Every line that needs the customer's approval carries why it is needed and what may happen
 * if it is not done; the customer reads both. A mechanic who cannot see prices leaves the price empty, or picks a
 * favourite, which brings its own price.
 */
@Component({
  selector: 'app-job-line-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, IbButtonDirective],
  templateUrl: './job-line-form.component.html',
})
export class JobLineFormComponent {
  readonly line = input<JobLineDto | null>(null);
  readonly favourites = input<readonly FavouriteDto[]>([]);
  readonly canSetPrices = input(false);
  readonly busy = input(false);
  readonly saved = output<LineDraft>();
  readonly cancelled = output<void>();

  protected readonly favouriteId = signal<string | null>(null);
  protected readonly submitted = signal(false);
  protected readonly form = new FormGroup({
    kind: new FormControl<JobLineKind>('Part', { nonNullable: true }),
    description: new FormControl('', { nonNullable: true, validators: [notBlank, Validators.maxLength(200)] }),
    reasonNeeded: new FormControl('', { nonNullable: true, validators: [reasonLength] }),
    impactIfNotDone: new FormControl('', { nonNullable: true, validators: [reasonLength] }),
    unit: new FormControl('pc', { nonNullable: true, validators: [notBlank, Validators.maxLength(16)] }),
    quantity: new FormControl('1', { nonNullable: true }),
    price: new FormControl('', { nonNullable: true }),
  });
  protected readonly chosenFavourite = computed(() => this.favourites().find((f) => f.id === this.favouriteId()) ?? null);
  protected readonly reasonMin = REASON_MIN;
  protected readonly reasonMax = REASON_MAX;

  constructor() {
    // A line keeps its favourite only while it still is that favourite: once the type, wording, unit or price is
    // changed, it is the person's own line and must not be priced from the favourite.
    const watch = this.form.valueChanges.subscribe(() => {
      const favourite = untracked(() => this.chosenFavourite());
      if (favourite && !this.matchesFavourite(favourite)) {
        this.favouriteId.set(null);
      }
    });
    inject(DestroyRef).onDestroy(() => watch.unsubscribe());

    effect(() => {
      const line = this.line();
      this.favouriteId.set(null);
      this.submitted.set(false);
      this.form.reset({
        kind: line?.kind ?? 'Part',
        description: line?.description ?? '',
        reasonNeeded: line?.reasonNeeded ?? '',
        impactIfNotDone: line?.impactIfNotDone ?? '',
        unit: line?.unit ?? 'pc',
        quantity: line?.plannedQuantity ?? '1',
        price: rupeesInput(line?.unitPricePaise),
      });
    });
  }

  protected pickFavourite(event: Event): void {
    const id = (event.target as HTMLSelectElement).value;
    const favourite = this.favourites().find((f) => f.id === id) ?? null;
    this.favouriteId.set(favourite?.id ?? null);
    if (favourite) {
      this.form.patchValue({
        kind: favourite.kind,
        description: favourite.description,
        reasonNeeded: favourite.reasonNeeded ?? '',
        impactIfNotDone: favourite.impactIfNotDone ?? '',
        unit: favourite.unit,
        price: rupeesInput(favourite.unitPricePaise),
      });
    }
  }

  /** Shows a length error once the person leaves the box or tries to save. */
  protected reasonInvalid(control: 'reasonNeeded' | 'impactIfNotDone'): boolean {
    const field = this.form.controls[control];
    return field.hasError('reasonLength') && (this.submitted() || field.touched);
  }

  /** Shows "required" once the person leaves the box or tries to save. */
  protected blankInvalid(control: 'description' | 'unit'): boolean {
    const field = this.form.controls[control];
    return field.hasError('blank') && (this.submitted() || field.touched);
  }

  private matchesFavourite(favourite: FavouriteDto): boolean {
    const value = this.form.getRawValue();
    return (
      value.kind === favourite.kind &&
      value.description.trim() === favourite.description.trim() &&
      value.unit.trim() === favourite.unit.trim() &&
      (!this.canSetPrices() || parseRupees(value.price) === parseRupees(rupeesInput(favourite.unitPricePaise)))
    );
  }

  protected quantityInvalid(): boolean {
    return this.submitted() && !isValidQuantity(this.form.controls.quantity.value);
  }

  protected priceInvalid(): boolean {
    const price = this.form.controls.price.value.trim();
    return this.submitted() && price !== '' && parseRupees(price) === null;
  }

  protected pricePreview(): string {
    return formatRupees(parseRupees(this.form.controls.price.value));
  }

  protected submit(): void {
    this.submitted.set(true);
    const value = this.form.getRawValue();
    const price = value.price.trim() === '' ? null : parseRupees(value.price);
    if (this.form.invalid || !isValidQuantity(value.quantity) || (value.price.trim() !== '' && price === null)) {
      return;
    }

    this.saved.emit({
      kind: value.kind,
      description: value.description.trim(),
      reasonNeeded: value.reasonNeeded.trim() || null,
      impactIfNotDone: value.impactIfNotDone.trim() || null,
      unit: value.unit.trim(),
      quantity: value.quantity.trim(),
      unitPricePaise: this.canSetPrices() && price !== null ? Number(price) : null,
      favouriteId: this.favouriteId(),
    });
  }
}
