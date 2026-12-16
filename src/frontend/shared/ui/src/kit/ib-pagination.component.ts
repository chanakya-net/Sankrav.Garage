import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { LucideChevronLeft, LucideChevronRight } from '@lucide/angular';

@Component({
  selector: 'ib-pagination',
  standalone: true,
  imports: [LucideChevronLeft, LucideChevronRight],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class.ib-pagination-container]': 'pageSizeLabel()' },
  templateUrl: './ib-pagination.component.html',
})
export class IbPaginationComponent {
  readonly page = input.required<number>();
  readonly pageSize = input.required<number>();
  readonly total = input.required<number>();
  readonly summaryText = input('');
  readonly prevLabel = input('');
  readonly nextLabel = input('');
  readonly loading = input(false);
  readonly pageSizeLabel = input('');
  readonly pageSizeOptions = input<readonly number[]>([20, 50, 100]);

  readonly pageChange = output<number>();
  readonly pageSizeChange = output<number>();

  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / Math.max(1, this.pageSize()))));

  changePageSize(value: string): void {
    const size = Number(value);
    if (size !== this.pageSize() && this.pageSizeOptions().includes(size)) {
      this.pageSizeChange.emit(size);
    }
  }

  goTo(nextPage: number): void {
    const clamped = Math.min(this.totalPages(), Math.max(1, nextPage));
    if (clamped !== this.page()) {
      this.pageChange.emit(clamped);
    }
  }
}
