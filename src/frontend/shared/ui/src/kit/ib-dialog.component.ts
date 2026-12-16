import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, output } from '@angular/core';
import { LucideX } from '@lucide/angular';
import {
  BrnDialog,
  BrnDialogContent,
  BrnDialogDescription,
  BrnDialogOverlay,
  BrnDialogTitle,
} from '@spartan-ng/brain/dialog';

export type IbDialogSize = 'sm' | 'md' | 'lg' | 'xl' | 'wide' | 'full';

@Component({
  selector: 'ib-dialog',
  standalone: true,
  imports: [
    BrnDialog,
    BrnDialogContent,
    BrnDialogDescription,
    BrnDialogOverlay,
    BrnDialogTitle,
    LucideX,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-dialog.component.html',
})
export class IbDialogComponent {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);

  readonly open = input(false);
  readonly title = input.required<string>();
  readonly eyebrow = input('');
  readonly subtitle = input('');
  readonly size = input<IbDialogSize>('md');
  readonly closeLabel = input('');
  readonly dismissible = input(true);
  readonly showFooter = input(true);
  readonly busy = input(false);
  readonly flushBody = input(false);
  readonly panelClass = input('');
  readonly role = input<'dialog' | 'alertdialog'>('dialog');

  readonly closed = output<void>();

  readonly overlayBackdropClass = computed(() =>
    !this.dismissible() || this.busy() ? 'ib-modal-backdrop ib-modal-backdrop--locked' : 'ib-modal-backdrop',
  );

  readonly overlayPaneClass = computed(() => {
    const classes = ['ib-modal-pane'];
    if (this.size() === 'full') {
      classes.push('ib-modal-pane--full');
    }
    const extra = this.panelClass().trim();
    if (extra) {
      classes.push(extra);
    }
    return classes.join(' ');
  });

  readonly modalClass = computed(() => {
    const classes = ['ib-modal'];
    if (this.size() !== 'md') {
      classes.push(`ib-modal--${this.size()}`);
    }
    if (this.flushBody()) {
      classes.push('ib-modal--flush');
    }
    return classes.join(' ');
  });

  private wasOpen = false;

  constructor() {
    effect(() => {
      const isOpen = this.open();
      if (isOpen) {
        this.wasOpen = true;
        setTimeout(() => {
          const preferred = this.document.querySelector<HTMLElement>(
            '.cdk-overlay-pane.ib-modal-pane [data-dialog-initial-focus]',
          );
          preferred?.focus();
        }, 0);
      } else if (this.wasOpen) {
        this.wasOpen = false;
        this.scheduleDetachedFocusFallback();
      }
    });

    const onKeydown = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && this.open() && (!this.dismissible() || this.busy())) {
        event.preventDefault();
      }
    };
    this.document.addEventListener('keydown', onKeydown, { capture: true });
    this.destroyRef.onDestroy(() => this.document.removeEventListener('keydown', onKeydown, { capture: true }));
  }

  requestClose(): void {
    if (!this.busy()) {
      this.closed.emit();
    }
  }

  onDialogClosed(): void {
    if (this.open()) {
      this.closed.emit();
    }
    this.scheduleDetachedFocusFallback();
  }

  private scheduleDetachedFocusFallback(): void {
    setTimeout(() => {
      if (this.open()) {
        return;
      }
      const active = this.document.activeElement;
      if (active && active !== this.document.body && active !== this.document.documentElement) {
        return;
      }
      const fallback =
        this.document.querySelector<HTMLElement>('[data-dialog-focus-fallback]') ??
        this.document.querySelector<HTMLElement>('main h1') ??
        this.document.querySelector<HTMLElement>('h1');
      if (fallback?.matches('h1, h2') && !fallback.hasAttribute('tabindex')) {
        fallback.tabIndex = -1;
      }
      fallback?.focus();
    }, 0);
  }
}
