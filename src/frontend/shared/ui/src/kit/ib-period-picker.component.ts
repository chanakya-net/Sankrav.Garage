import type { ElementRef } from '@angular/core';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  output,
  signal,
  viewChildren,
} from '@angular/core';
import { LucideChevronLeft, LucideChevronRight } from '@lucide/angular';

import { IbButtonDirective } from './ib-button.directive';
import {
  MONTHS_PER_QUARTER,
  MONTHS_PER_YEAR,
  QUARTERS_PER_YEAR,
  alignToQuarterStart,
  formatYearMonth,
  normalizeFiscalStartMonth,
  ordinalToYearMonth,
  parseYearMonth,
} from './ib-period-picker.utils';

export type IbPeriodPickerMode = 'month' | 'quarter';

interface RawPeriodCell {
  readonly index: number;
  readonly value: string;
  readonly label: string;
  readonly selected: boolean;
  readonly disabled: boolean;
}

export interface IbPeriodPickerCell extends RawPeriodCell {
  readonly tabIndex: number;
}

const MONTH_GRID_COLUMNS = 3;
const QUARTER_GRID_COLUMNS = 2;

@Component({
  selector: 'ib-period-picker',
  standalone: true,
  imports: [IbButtonDirective, LucideChevronLeft, LucideChevronRight],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-period-picker.component.html',
  styleUrl: './ib-period-picker.component.css',
})
export class IbPeriodPickerComponent {
  readonly mode = input<IbPeriodPickerMode>('month');
  readonly value = input<string | null>(null);
  readonly min = input<string | null>(null);
  readonly max = input<string | null>(null);
  readonly fiscalYearStartMonth = input<number>(4);
  readonly fiscalYear = input.required<number>();
  readonly yearLabel = input<string>('');
  readonly monthLabels = input<readonly string[]>([]);
  readonly quarterLabels = input<readonly string[]>([]);
  readonly previousYearLabel = input<string>('');
  readonly nextYearLabel = input<string>('');
  readonly ariaLabel = input<string>('');

  readonly valueChange = output<string>();
  readonly yearChange = output<number>();

  private readonly cellButtons = viewChildren<ElementRef<HTMLButtonElement>>('periodCell');
  private readonly focusedIndex = signal<number | null>(null);

  private readonly startMonth = computed(() => normalizeFiscalStartMonth(this.fiscalYearStartMonth()));
  private readonly minOrdinal = computed(() => parseYearMonth(this.min())?.ordinal ?? null);
  private readonly maxOrdinal = computed(() => parseYearMonth(this.max())?.ordinal ?? null);
  private readonly gridColumns = computed(() =>
    this.mode() === 'quarter' ? QUARTER_GRID_COLUMNS : MONTH_GRID_COLUMNS,
  );

  private readonly normalizedSelectedValue = computed<string | null>(() => {
    const parsed = parseYearMonth(this.value());
    if (!parsed) {
      return null;
    }
    return this.mode() === 'quarter'
      ? alignToQuarterStart(parsed, this.startMonth())
      : formatYearMonth(parsed.year, parsed.month);
  });

  protected readonly displayYearLabel = computed(
    () => this.yearLabel().trim() || String(this.fiscalYear()),
  );
  protected readonly resolvedAriaLabel = computed(() => this.ariaLabel().trim() || null);
  protected readonly resolvedPreviousYearLabel = computed(
    () => this.previousYearLabel().trim() || null,
  );
  protected readonly resolvedNextYearLabel = computed(() => this.nextYearLabel().trim() || null);
  protected readonly gridClass = computed(() =>
    this.mode() === 'quarter'
      ? 'ib-period-picker__grid ib-period-picker__grid--quarter'
      : 'ib-period-picker__grid ib-period-picker__grid--month',
  );

  protected readonly previousYearDisabled = computed(() => {
    const min = this.minOrdinal();
    if (min === null) {
      return false;
    }
    const prevYearStartOrdinal = (this.fiscalYear() - 1) * MONTHS_PER_YEAR + (this.startMonth() - 1);
    const lastOffset =
      this.mode() === 'quarter'
        ? (QUARTERS_PER_YEAR - 1) * MONTHS_PER_QUARTER
        : MONTHS_PER_YEAR - 1;
    return prevYearStartOrdinal + lastOffset < min;
  });

  protected readonly nextYearDisabled = computed(() => {
    const max = this.maxOrdinal();
    if (max === null) {
      return false;
    }
    const nextYearStartOrdinal = (this.fiscalYear() + 1) * MONTHS_PER_YEAR + (this.startMonth() - 1);
    return nextYearStartOrdinal > max;
  });

  protected readonly cells = computed<readonly IbPeriodPickerCell[]>(() => {
    const rawCells = this.buildRawCells();
    const activeTabIndex = this.resolveActiveTabIndex(rawCells);
    return rawCells.map((cell) => ({
      ...cell,
      tabIndex: cell.index === activeTabIndex ? 0 : -1,
    }));
  });

  protected goToPreviousYear(): void {
    if (this.previousYearDisabled()) {
      return;
    }
    this.focusedIndex.set(null);
    this.yearChange.emit(this.fiscalYear() - 1);
  }

  protected goToNextYear(): void {
    if (this.nextYearDisabled()) {
      return;
    }
    this.focusedIndex.set(null);
    this.yearChange.emit(this.fiscalYear() + 1);
  }

  protected selectCell(cell: IbPeriodPickerCell): void {
    if (cell.disabled) {
      return;
    }
    this.focusedIndex.set(cell.index);
    if (cell.value !== this.value()) {
      this.valueChange.emit(cell.value);
    }
  }

  protected onCellFocus(index: number): void {
    this.focusedIndex.set(index);
  }

  protected onCellKeydown(event: KeyboardEvent, index: number): void {
    const targetIndex = this.resolveNavigationTarget(event.key, index);
    if (targetIndex === undefined) {
      return;
    }
    event.preventDefault();
    if (targetIndex === null || targetIndex === index) {
      return;
    }
    this.focusedIndex.set(targetIndex);
    this.cellButtons()[targetIndex]?.nativeElement.focus();
  }

  private buildRawCells(): readonly RawPeriodCell[] {
    const mode = this.mode();
    const baseOrdinal = this.fiscalYear() * MONTHS_PER_YEAR + (this.startMonth() - 1);
    const min = this.minOrdinal();
    const max = this.maxOrdinal();
    const selected = this.normalizedSelectedValue();
    const count = mode === 'quarter' ? QUARTERS_PER_YEAR : MONTHS_PER_YEAR;
    const step = mode === 'quarter' ? MONTHS_PER_QUARTER : 1;
    const labels = mode === 'quarter' ? this.quarterLabels() : this.monthLabels();
    const items: RawPeriodCell[] = [];

    for (let index = 0; index < count; index++) {
      const cellOrdinal = baseOrdinal + index * step;
      const { year, month } = ordinalToYearMonth(cellOrdinal);
      const cellValue = formatYearMonth(year, month);
      const fallbackLabel = mode === 'quarter' ? `Q${index + 1}` : String(month).padStart(2, '0');
      items.push({
        index,
        value: cellValue,
        label: labels[index] || fallbackLabel,
        selected: selected === cellValue,
        disabled: (min !== null && cellOrdinal < min) || (max !== null && cellOrdinal > max),
      });
    }

    return items;
  }

  private resolveActiveTabIndex(rawCells: readonly RawPeriodCell[]): number {
    const focused = this.focusedIndex();
    if (focused !== null && focused >= 0 && focused < rawCells.length && !rawCells[focused].disabled) {
      return focused;
    }
    const selectedIndex = rawCells.findIndex((cell) => cell.selected && !cell.disabled);
    if (selectedIndex !== -1) {
      return selectedIndex;
    }
    return rawCells.findIndex((cell) => !cell.disabled);
  }

  private resolveNavigationTarget(key: string, index: number): number | null | undefined {
    switch (key) {
      case 'ArrowRight':
        return this.findNextEnabledIndex(index, 1);
      case 'ArrowLeft':
        return this.findNextEnabledIndex(index, -1);
      case 'ArrowDown':
        return this.findNextEnabledIndex(index, this.gridColumns());
      case 'ArrowUp':
        return this.findNextEnabledIndex(index, -this.gridColumns());
      case 'Home':
        return this.findBoundaryEnabledIndex(true);
      case 'End':
        return this.findBoundaryEnabledIndex(false);
      default:
        return undefined;
    }
  }

  private findNextEnabledIndex(fromIndex: number, step: number): number | null {
    const items = this.cells();
    for (let next = fromIndex + step; next >= 0 && next < items.length; next += step) {
      if (!items[next].disabled) {
        return next;
      }
    }
    return null;
  }

  private findBoundaryEnabledIndex(first: boolean): number | null {
    const items = this.cells();
    if (first) {
      const index = items.findIndex((cell) => !cell.disabled);
      return index === -1 ? null : index;
    }
    for (let index = items.length - 1; index >= 0; index--) {
      if (!items[index].disabled) {
        return index;
      }
    }
    return null;
  }
}
