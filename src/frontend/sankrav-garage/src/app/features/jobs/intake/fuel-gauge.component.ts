import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { FUEL_LEVEL_MAX } from '../../../core/api/jobs.contracts';

/** Nine gauge steps from empty (0) to full (8), matching the needle on a fuel gauge. */
@Component({
  selector: 'app-fuel-gauge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe],
  templateUrl: './fuel-gauge.component.html',
})
export class FuelGaugeComponent {
  readonly value = input<number | null>(null);
  readonly labelledBy = input('');
  readonly valueChange = output<number>();

  protected readonly steps = Array.from({ length: FUEL_LEVEL_MAX + 1 }, (_, i) => i);
  private readonly focusStep = computed(() => this.value() ?? 0);

  protected select(step: number): void {
    this.valueChange.emit(step);
  }

  protected tabIndexFor(step: number): number {
    return step === this.focusStep() ? 0 : -1;
  }

  protected buttonClass(step: number): string {
    const base = 'flex min-h-[48px] min-w-0 items-end justify-center rounded-[var(--ib-radius-sm)] border p-1';
    return this.value() === step
      ? `${base} border-[var(--ib-primary)] bg-[var(--ib-primary-soft)]`
      : `${base} border-[var(--ib-border)] bg-[var(--ib-surface)]`;
  }

  protected barClass(step: number): string {
    const current = this.value();
    const fill = current !== null && step <= current ? 'bg-[var(--ib-primary)]' : 'bg-[var(--ib-surface-2)]';
    return `block w-full rounded-[2px] ${fill}`;
  }

  protected onKeydown(event: KeyboardEvent): void {
    const delta = keyDelta(event.key);
    if (delta === 0) {
      return;
    }
    event.preventDefault();
    const next = Math.min(FUEL_LEVEL_MAX, Math.max(0, (this.value() ?? 0) + delta));
    this.valueChange.emit(next);
    const group = (event.currentTarget as HTMLElement | null)?.parentElement;
    setTimeout(() => group?.querySelector<HTMLElement>(`[data-step="${next}"]`)?.focus(), 0);
  }
}

function keyDelta(key: string): number {
  if (key === 'ArrowRight' || key === 'ArrowUp') {
    return 1;
  }
  if (key === 'ArrowLeft' || key === 'ArrowDown') {
    return -1;
  }
  return 0;
}
