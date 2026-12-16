import { ChangeDetectionStrategy, Component, DestroyRef, effect, inject, input, signal } from '@angular/core';
import { OutboxService } from '../../../core/outbox/outbox.service';

/** The preview of a photo still on the phone, read from IndexedDB into a short-lived blob: URL. */
@Component({
  selector: 'app-outbox-thumb',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (url(); as src) {
      <img class="h-full w-full object-cover" [src]="src" alt="" />
    }
  `,
  host: { class: 'block h-full w-full' },
})
export class OutboxThumbComponent {
  private readonly outbox = inject(OutboxService);
  readonly itemId = input.required<string>();
  protected readonly url = signal<string | null>(null);

  constructor() {
    effect((onCleanup) => {
      const id = this.itemId();
      let created: string | null = null;
      let alive = true;
      void this.outbox.previewBlob(id).then((blob) => {
        if (alive && blob) {
          created = URL.createObjectURL(blob);
          this.url.set(created);
        }
      });
      onCleanup(() => {
        alive = false;
        if (created) {
          URL.revokeObjectURL(created);
        }
        this.url.set(null);
      });
    });
    inject(DestroyRef).onDestroy(() => this.url.set(null));
  }
}
