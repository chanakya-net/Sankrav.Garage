import { DOCUMENT } from '@angular/common';
import type { ElementRef } from '@angular/core';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { LucideChevronDown } from '@lucide/angular';
import { BrnPopover, BrnPopoverContent } from '@spartan-ng/brain/popover';

let nextAutocompleteId = 0;

@Component({
  selector: 'ib-autocomplete',
  standalone: true,
  imports: [BrnPopover, BrnPopoverContent, LucideChevronDown],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-autocomplete.component.html',
})
export class IbAutocompleteComponent {
  private readonly document = inject(DOCUMENT);

  readonly options = input<readonly string[]>([]);
  readonly value = input<string | null | undefined>('');
  readonly filterLocally = input(true);
  readonly disabled = input(false);
  readonly showToggle = input(true);
  readonly mono = input(false);
  readonly listId = input(`ib-autocomplete-list-${++nextAutocompleteId}`);
  readonly ariaLabel = input('');

  readonly selected = output<string>();

  private readonly anchorRef = viewChild<ElementRef<HTMLElement>>('anchor');

  readonly isOpen = signal(false);
  readonly activeIndex = signal(-1);
  readonly panelWidth = signal<number | null>(null);
  private readonly typedQuery = signal<string | null>(null);

  readonly filteredOptions = computed<readonly string[]>(() => {
    const all = this.options();
    if (!this.filterLocally()) {
      return all;
    }
    const raw = (this.typedQuery() ?? this.value() ?? '').trim().toLowerCase();
    if (!raw) {
      return all;
    }
    const exactMatch = all.some((option) => option.toLowerCase() === raw);
    if (exactMatch) {
      return all;
    }
    return all.filter((option) => option.toLowerCase().includes(raw));
  });

  openMenu(): void {
    if (this.disabled()) {
      return;
    }
    this.measureAnchor();
    this.isOpen.set(true);
  }

  toggleMenu(): void {
    if (this.disabled()) {
      return;
    }
    if (this.isOpen()) {
      this.closeMenu();
      return;
    }
    this.typedQuery.set('');
    this.measureAnchor();
    this.isOpen.set(true);
  }

  closeMenu(): void {
    this.isOpen.set(false);
    this.activeIndex.set(-1);
    this.typedQuery.set(null);
  }

  onFocusOut(event: FocusEvent): void {
    const host = this.anchorRef()?.nativeElement;
    const next = event.relatedTarget;
    if (host && next instanceof Node && host.contains(next)) {
      return;
    }
    this.closeMenu();
  }

  onInput(event: Event): void {
    const target = event.target;
    if (!(target instanceof HTMLInputElement)) {
      return;
    }
    this.typedQuery.set(target.value);
    this.activeIndex.set(-1);
    this.measureAnchor();
    this.isOpen.set(true);
  }

  onKeydown(event: KeyboardEvent): void {
    const items = this.filteredOptions();
    if (['ArrowDown', 'ArrowUp'].includes(event.key)) {
      this.moveActiveOption(event, items.length);
      return;
    }
    if ((event.key === 'Home' || event.key === 'End') && this.isOpen() && items.length > 0) {
      event.preventDefault();
      this.setActive(event.key === 'Home' ? 0 : items.length - 1);
      return;
    }
    if (event.key === 'Enter' && this.isOpen() && this.activeIndex() >= 0) {
      const choice = items[this.activeIndex()];
      if (choice !== undefined) {
        event.preventDefault();
        event.stopPropagation();
        this.choose(choice);
      }
      return;
    }
    if (event.key === 'Escape' && this.isOpen()) {
      event.preventDefault();
      event.stopPropagation();
      this.closeMenu();
      return;
    }
    if (event.key === 'Tab' && this.isOpen()) {
      this.closeMenu();
    }
  }

  private moveActiveOption(event: KeyboardEvent, count: number): void {
    if (count === 0) return;
    event.preventDefault();
    const down = event.key === 'ArrowDown';
    if (!this.isOpen()) {
      this.measureAnchor();
      this.isOpen.set(true);
      this.setActive(down ? 0 : count - 1);
      return;
    }
    if (down) {
      this.setActive((this.activeIndex() + 1) % count);
      return;
    }
    this.setActive(this.activeIndex() <= 0 ? count - 1 : this.activeIndex() - 1);
  }

  choose(option: string): void {
    this.selected.emit(option);
    this.closeMenu();
  }

  onPopoverClosed(): void {
    if (this.isOpen()) {
      this.closeMenu();
    }
  }

  private setActive(index: number): void {
    this.activeIndex.set(index);
    queueMicrotask(() => {
      const list = this.document.getElementById(this.listId());
      const option = list?.querySelector<HTMLElement>(`[data-option-index="${index}"]`);
      if (option && typeof option.scrollIntoView === 'function') {
        option.scrollIntoView({ block: 'nearest' });
      }
    });
  }

  private measureAnchor(): void {
    const width = this.anchorRef()?.nativeElement.getBoundingClientRect().width ?? 0;
    if (width > 0) {
      this.panelWidth.set(Math.round(width));
    }
  }
}
