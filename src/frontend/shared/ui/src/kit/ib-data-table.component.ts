import { NgTemplateOutlet } from '@angular/common';
import type { TemplateRef } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { LucideArrowDown, LucideArrowUp, LucideArrowUpDown } from '@lucide/angular';

export type IbSortDirection = 'asc' | 'desc' | null;

export interface IbSortState {
  columnId: string;
  direction: IbSortDirection;
}

export interface IbTableColumn<T> {
  id: string;
  header: string;
  align?: 'left' | 'right';
  sortable?: boolean;
  sortKey?: (row: T) => string | number | Date | null | undefined;
  cell?: (row: T) => string | number | null | undefined;
  template?: TemplateRef<{ $implicit: T; row: T }>;
  width?: string;
}

@Component({
  selector: 'ib-data-table',
  standalone: true,
  imports: [NgTemplateOutlet, LucideArrowDown, LucideArrowUp, LucideArrowUpDown],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-data-table.component.html',
})
export class IbDataTableComponent<T> {
  readonly rows = input.required<readonly T[]>();
  readonly columns = input.required<readonly IbTableColumn<T>[]>();
  readonly trackBy = input<((row: T, index: number) => string | number) | null>(null);
  readonly ariaLabel = input('');
  readonly scrollLabel = input('');
  readonly loading = input(false);
  readonly skeletonCount = input(5);
  readonly clickable = input(false);
  readonly manualSort = input(false);

  readonly rowClick = output<T>();
  readonly sortChange = output<IbSortState>();

  readonly sort = signal<IbSortState>({ columnId: '', direction: null });

  readonly skeletonRows = computed(() => Array.from({ length: this.skeletonCount() }, (_, index) => index));

  readonly displayedRows = computed<readonly T[]>(() => {
    const source = this.rows();
    const current = this.sort();
    if (this.manualSort() || !current.columnId || !current.direction) {
      return source;
    }
    const column = this.columns().find((item) => item.id === current.columnId);
    if (!column) {
      return source;
    }
    const read = column.sortKey ?? column.cell;
    if (!read) {
      return source;
    }
    const factor = current.direction === 'asc' ? 1 : -1;
    return [...source].sort((left, right) => {
      const a = read(left);
      const b = read(right);
      if (a === b) {
        return 0;
      }
      if (a === null || a === undefined) {
        return 1;
      }
      if (b === null || b === undefined) {
        return -1;
      }
      if (typeof a === 'number' && typeof b === 'number') {
        return (a - b) * factor;
      }
      if (a instanceof Date && b instanceof Date) {
        return (a.getTime() - b.getTime()) * factor;
      }
      return String(a).localeCompare(String(b), undefined, { numeric: true }) * factor;
    });
  });

  toggleSort(columnId: string): void {
    const current = this.sort();
    let nextDirection: IbSortDirection = 'asc';
    if (current.columnId === columnId) {
      nextDirection = current.direction === 'asc' ? 'desc' : current.direction === 'desc' ? null : 'asc';
    }
    const next: IbSortState = { columnId: nextDirection ? columnId : '', direction: nextDirection };
    this.sort.set(next);
    this.sortChange.emit(next);
  }

  ariaSort(columnId: string): 'ascending' | 'descending' | 'none' | null {
    const current = this.sort();
    if (current.columnId !== columnId || !current.direction) {
      return 'none';
    }
    return current.direction === 'asc' ? 'ascending' : 'descending';
  }

  trackRow(row: T, index: number): string | number {
    const custom = this.trackBy();
    return custom ? custom(row, index) : index;
  }

  onRowClick(row: T): void {
    if (this.clickable()) {
      this.rowClick.emit(row);
    }
  }
}
