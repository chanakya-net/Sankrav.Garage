import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { LucideAlertCircle } from '@lucide/angular';

@Component({
  selector: 'ib-error-banner',
  standalone: true,
  imports: [LucideAlertCircle],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-error-banner.component.html',
})
export class IbErrorBannerComponent {
  readonly message = input<string | null | undefined>('');
  readonly retryLabel = input('');
  readonly retry = output<void>();
}
