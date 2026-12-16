import {
  afterNextRender, ChangeDetectionStrategy, Component, computed, DestroyRef, inject, Injector, input, output, signal, viewChild,
} from '@angular/core';
import type { OnChanges, SimpleChanges, ElementRef } from '@angular/core';
import { LucideCheck, LucideChevronDown, LucideSearch, LucideX } from '@lucide/angular';
import { BrnPopover, BrnPopoverContent } from '@spartan-ng/brain/popover';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import type { Observable } from 'rxjs';
import { IbSearchDebounce } from './ib-search-debounce';

export interface IbRecordChoice {
  readonly id: string;
  readonly label: string;
}

export interface IbRecordChoicePage {
  readonly items: readonly IbRecordChoice[];
  readonly nextCursor: string | null;
}

export interface IbRecordPickerLabels {
  readonly choose: string;
  readonly filter: string;
  readonly more: string;
  readonly empty: string;
  readonly retry: string;
  readonly clear: string;
}

let nextPickerId = 0;

@Component({
  selector: 'ib-record-picker',
  standalone: true,
  imports: [BrnPopover, BrnPopoverContent, LucideCheck, LucideChevronDown, LucideSearch, LucideX],
  templateUrl: './ib-record-picker.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class IbRecordPickerComponent implements OnChanges {
  readonly load = input.required<(query: string, after: string | null) => Observable<IbRecordChoicePage>>();
  readonly scope = input.required<string>();
  readonly labels = input.required<IbRecordPickerLabels>();
  readonly value = input<string | null>('');
  readonly valueLabel = input('');
  readonly disabled = input(false);
  readonly clearable = input(false);
  readonly resolveValue = input(false);
  readonly retainSelection = input(true);
  readonly refreshVersion = input(0);
  readonly controlId = input<string>();
  readonly resolved = output<IbRecordChoice | null>();
  readonly picked = output<IbRecordChoice | null>();

  private readonly instanceId = ++nextPickerId;
  protected readonly panelId = `ib-record-picker-panel-${this.instanceId}`;
  protected readonly listboxId = `ib-record-picker-list-${this.instanceId}`;

  protected readonly open = signal(false);
  protected readonly query = signal('');
  protected readonly rows = signal<readonly IbRecordChoice[]>([]);
  protected readonly selection = signal<IbRecordChoice | null>(null);
  protected readonly after = signal<string | null>(null);
  protected readonly pending = signal(false);
  protected readonly failed = signal(false);
  protected readonly activeIndex = signal(-1);
  protected readonly panelWidth = signal<number | null>(null);

  protected readonly hasSelection = computed(() => Boolean(this.selection()?.label || this.valueLabel()));
  protected readonly displayLabel = computed(() => this.selection()?.label || this.valueLabel() || this.labels().choose);
  protected readonly showClearTrigger = computed(() => this.clearable() && Boolean(this.value()) && !this.disabled());

  private readonly trigger = viewChild.required<ElementRef<HTMLButtonElement>>('trigger');
  private readonly filterInput = viewChild<ElementRef<HTMLInputElement>>('filterBox');
  private readonly panelRef = viewChild<ElementRef<HTMLElement>>('panel');
  private readonly injector = inject(Injector);
  private readonly search = new IbSearchDebounce();
  private loadedPages = 0;
  private readonly cancel = new Subject<void>();
  private generation = 0;
  private readonly cancelLabel = new Subject<void>();
  private labelGeneration = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.invalidate();
      this.invalidateLabel();
    });
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['scope'] || changes['load']) {
      this.close();
      this.selection.set(null);
    } else if (changes['disabled']) {
      this.close();
    }
    const refreshed = Boolean(changes['refreshVersion']);
    if (refreshed && this.open() && !this.disabled()) {
      void this.fetch(true);
    }
    if (changes['value'] && this.selection()?.id !== this.value()) {
      this.selection.set(null);
    }
    this.refreshSelectionLabel(refreshed);
  }

  private refreshSelectionLabel(refreshed: boolean): void {
    const generation = this.invalidateLabel();
    const id = this.value();
    if (id && (!this.selection() || refreshed) && !this.valueLabel() && this.resolveValue() && !this.disabled()) {
      void this.resolveLabel(id, generation);
    }
  }

  focus(): void {
    this.trigger().nativeElement.focus();
  }

  protected toggle(): void {
    if (this.disabled()) return;
    if (this.open()) {
      this.close();
      return;
    }
    this.openPicker();
  }

  protected onPopoverClosed(): void {
    if (this.open()) this.close();
  }

  protected onTriggerKeydown(event: KeyboardEvent): void {
    if (this.disabled()) return;
    if ((event.key === 'ArrowDown' || event.key === 'ArrowUp') && !this.open()) {
      event.preventDefault();
      this.openPicker();
      return;
    }
    if (event.key === 'Escape' && this.open()) this.dismiss(event);
  }

  protected onPanelKeydown(event: KeyboardEvent): void {
    if (event.key === 'Escape') {
      this.dismiss(event);
      return;
    }
    const items = this.rows();
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      if (items.length === 0) return;
      event.preventDefault();
      const delta = event.key === 'ArrowDown' ? 1 : -1;
      const current = this.activeIndex();
      const next = delta > 0 ? (current + 1) % items.length : current <= 0 ? items.length - 1 : current - 1;
      this.setActive(next);
      return;
    }
    if (event.key === 'Enter' && event.target === this.filterInput()?.nativeElement) {
      const choice = items[this.activeIndex()];
      if (choice && !this.pending()) {
        event.preventDefault();
        event.stopPropagation();
        this.select(choice);
      }
    }
  }

  protected filter(query: string): void {
    this.loadedPages = 0;
    this.query.set(query);
    this.rows.set([]);
    this.after.set(null);
    this.activeIndex.set(-1);
    this.invalidate();
    this.failed.set(false);
    this.pending.set(true);
    this.search.schedule(query, () => void this.fetch());
  }

  private focusedRow(refresh: boolean): Element | null {
    const focused = this.trigger().nativeElement.ownerDocument.activeElement;
    const panel = this.panelRef()?.nativeElement;
    return refresh && panel && focused && panel.contains(focused) ? focused : null;
  }

  protected async fetch(refresh = false): Promise<void> {
    const generation = this.invalidate();
    const rowFocus = this.focusedRow(refresh);
    this.pending.set(true);
    this.failed.set(false);
    const query = this.query().trim();
    const depth = refresh ? Math.max(this.loadedPages, 1) : 1;
    const records = new Map((refresh ? [] : this.rows()).map(row => [row.id, row]));
    let cursor = refresh ? null : this.after();
    let pages = 0;
    try {
      do {
        const page = await firstValueFrom(this.load()(query, cursor).pipe(takeUntil(this.cancel)));
        if (generation !== this.generation) return;
        for (const row of page.items) records.set(row.id, row);
        cursor = page.nextCursor;
        pages++;
      } while (cursor && pages < depth);
      this.updateRows([...records.values()], refresh, pages, cursor);
      if (rowFocus) this.restoreFocusIfRemoved(rowFocus);
    } catch {
      if (generation !== this.generation) return;
      if (refresh) {
        this.rows.set([]);
        this.after.set(null);
        this.loadedPages = 0;
        if (rowFocus) this.restoreFocusIfRemoved(rowFocus);
      }
      this.failed.set(true);
    } finally {
      if (generation === this.generation) this.pending.set(false);
    }
  }

  private updateRows(nextRows: IbRecordChoice[], refresh: boolean, pages: number, cursor: string | null): void {
    this.rows.set(nextRows);
    this.loadedPages = refresh ? pages : this.loadedPages + pages;
    this.after.set(cursor);
    if (this.activeIndex() >= nextRows.length) this.activeIndex.set(nextRows.length - 1);
  }

  protected select(item: IbRecordChoice | null): void {
    if (item && this.pending()) return;
    this.invalidateLabel();
    this.selection.set(this.retainSelection() ? item : null);
    this.picked.emit(item);
    this.close();
    this.focus();
  }

  protected clearInline(event: Event): void {
    event.stopPropagation();
    if (!this.disabled()) this.select(null);
  }

  protected dismiss(event: Event): void {
    if (!this.open()) return;
    event.preventDefault();
    event.stopPropagation();
    this.close();
    this.focus();
  }

  private openPicker(): void {
    if (this.open()) return;
    const width = this.trigger().nativeElement.getBoundingClientRect().width;
    if (width > 0) this.panelWidth.set(Math.round(width));
    this.open.set(true);
    this.activeIndex.set(-1);
    this.filter('');
    afterNextRender(() => {
      if (this.open()) this.filterInput()?.nativeElement.focus();
    }, { injector: this.injector });
  }

  private setActive(index: number): void {
    this.activeIndex.set(index);
    queueMicrotask(() => {
      const option = this.panelRef()?.nativeElement.querySelector<HTMLElement>(`[data-option-index="${index}"]`);
      if (option && typeof option.scrollIntoView === 'function') option.scrollIntoView({ block: 'nearest' });
    });
  }

  private invalidateLabel(): number {
    ++this.labelGeneration;
    this.cancelLabel.next();
    return this.labelGeneration;
  }

  private async resolveLabel(id: string, generation: number): Promise<void> {
    try {
      const page = await firstValueFrom(this.load()(id, null).pipe(takeUntil(this.cancelLabel)));
      if (generation !== this.labelGeneration || this.value() !== id) return;
      const selected = page.items.find(item => item.id === id) ?? null;
      this.selection.set(selected);
      this.resolved.emit(selected);
    } catch {
      if (generation === this.labelGeneration) {
        this.selection.set(null);
        this.resolved.emit(null);
      }
    }
  }

  private restoreFocusIfRemoved(previous: Element): void {
    afterNextRender(() => {
      if (this.open() && !previous.isConnected && previous.ownerDocument.activeElement === previous.ownerDocument.body) {
        this.filterInput()?.nativeElement.focus();
      }
    }, { injector: this.injector });
  }

  private close(): void {
    this.invalidate();
    this.open.set(false);
    this.pending.set(false);
    this.failed.set(false);
    this.rows.set([]);
    this.after.set(null);
    this.query.set('');
    this.activeIndex.set(-1);
  }

  private invalidate(): number {
    this.search.cancel();
    ++this.generation;
    this.cancel.next();
    return this.generation;
  }
}
