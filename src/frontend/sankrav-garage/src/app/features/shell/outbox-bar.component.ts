import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideCloudUpload, LucideTriangleAlert, LucideWifiOff } from '@lucide/angular';
import { OutboxService } from '../../core/outbox/outbox.service';

/** "N waiting" on every screen, so nobody closes the app thinking the photos are saved (S3-4). */
@Component({
  selector: 'app-outbox-bar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, LucideCloudUpload, LucideTriangleAlert, LucideWifiOff],
  template: `
    @if (outbox.waitingCount() > 0 || outbox.failedCount() > 0 || outbox.storageWasRefused()) {
      <div
        class="border-b border-[var(--ib-warn-border)] bg-[var(--ib-warn-bg)] px-4 py-2 text-sm text-[var(--ib-warn-fg)] sm:px-6"
        role="status"
        data-testid="outbox-bar">
        <div class="mx-auto flex max-w-5xl flex-wrap items-center gap-x-3 gap-y-1">
          @if (outbox.waitingCount() > 0) {
            <span class="inline-flex items-center gap-1.5 font-semibold" data-testid="outbox-waiting">
              @if (outbox.online()) {
                <svg lucideCloudUpload [size]="15" aria-hidden="true"></svg>
              } @else {
                <svg lucideWifiOff [size]="15" aria-hidden="true"></svg>
              }
              {{ 'outbox.waiting' | transloco: { count: outbox.waitingCount() } }}
            </span>
            @if (!outbox.online()) {
              <span>{{ 'outbox.offline' | transloco }}</span>
            } @else if (outbox.needsAppOpen) {
              <span data-testid="outbox-keep-open">{{ 'outbox.keepOpen' | transloco }}</span>
            }
          }
          @if (outbox.failedCount() > 0) {
            <span class="inline-flex items-center gap-1.5 font-semibold text-[var(--ib-danger-fg)]" data-testid="outbox-failed">
              <svg lucideTriangleAlert [size]="15" aria-hidden="true"></svg>
              {{ 'outbox.failed' | transloco: { count: outbox.failedCount() } }}
            </span>
          }
          @if (outbox.storageWasRefused()) {
            <span>{{ 'outbox.storageRefused' | transloco }}</span>
          }
        </div>
      </div>
    }
  `,
})
export class OutboxBarComponent {
  protected readonly outbox = inject(OutboxService);
}
