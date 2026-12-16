import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, inject, signal } from '@angular/core';
import { LucideChevronLeft, LucideChevronRight } from '@lucide/angular';

/**
 * Wraps a row that scrolls sideways (the photo categories). It shows a faded edge with an arrow on the
 * side that has more to see, so a person on a narrow phone knows to swipe. The arrow also scrolls when
 * tapped, and a half-hidden item scrolls fully into view when chosen.
 */
@Component({
  selector: 'garage-scroll-hint',
  standalone: true,
  imports: [LucideChevronLeft, LucideChevronRight],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'relative block min-w-0' },
  template: `
    <ng-content />
    @if (canLeft()) {
      <button type="button" tabindex="-1" aria-hidden="true" data-testid="scroll-hint-left"
              class="garage-scroll-hint garage-scroll-hint--left" (click)="page(-1)">
        <svg lucideChevronLeft [size]="18" [strokeWidth]="2.5"></svg>
      </button>
    }
    @if (canRight()) {
      <button type="button" tabindex="-1" aria-hidden="true" data-testid="scroll-hint-right"
              class="garage-scroll-hint garage-scroll-hint--right" (click)="page(1)">
        <svg lucideChevronRight [size]="18" [strokeWidth]="2.5"></svg>
      </button>
    }
  `,
})
export class ScrollHintComponent {
  protected readonly canLeft = signal(false);
  protected readonly canRight = signal(false);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private row: HTMLElement | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const row = this.host.nativeElement.querySelector<HTMLElement>('.ib-segmented');
      if (!row) {
        return;
      }
      this.row = row;
      const update = () => this.update();
      const sizes = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(update);
      const watchChildren = () => {
        sizes?.disconnect();
        sizes?.observe(row);
        Array.from(row.children).forEach((child) => sizes?.observe(child));
      };
      // Counts change the labels' width, and a label change can add or remove an item.
      const children = new MutationObserver(() => {
        watchChildren();
        update();
      });
      const choose = (event: Event) => {
        if (event.target instanceof Element) {
          event.target.closest('.ib-segmented__item')?.scrollIntoView({ inline: 'nearest', block: 'nearest' });
        }
      };
      row.addEventListener('scroll', update, { passive: true });
      row.addEventListener('click', choose);
      children.observe(row, { childList: true, subtree: true, characterData: true });
      watchChildren();
      update();
      destroyRef.onDestroy(() => {
        sizes?.disconnect();
        children.disconnect();
        row.removeEventListener('scroll', update);
        row.removeEventListener('click', choose);
      });
    });
  }

  protected page(direction: 1 | -1): void {
    this.row?.scrollBy({ left: direction * this.row.clientWidth * 0.6, behavior: 'smooth' });
  }

  private update(): void {
    const row = this.row;
    if (!row) {
      return;
    }
    // Right-to-left layouts report a negative scrollLeft; the distance from the start is what matters.
    const fromStart = Math.abs(row.scrollLeft);
    const rest = row.scrollWidth - row.clientWidth - fromStart;
    const rtl = getComputedStyle(row).direction === 'rtl';
    const atStartSide = fromStart > 2;
    const atEndSide = rest > 2;
    this.canLeft.set(rtl ? atEndSide : atStartSide);
    this.canRight.set(rtl ? atStartSide : atEndSide);
  }
}
