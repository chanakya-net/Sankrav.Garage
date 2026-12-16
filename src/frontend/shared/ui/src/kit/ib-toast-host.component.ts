import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { LucideAlertCircle, LucideAlertTriangle, LucideCheckCircle2, LucideInfo, LucideX } from '@lucide/angular';

import { IbToastService, type IbToastMessage } from './ib-toast.service';

@Component({
  selector: 'ib-toast-host',
  standalone: true,
  imports: [LucideAlertCircle, LucideAlertTriangle, LucideCheckCircle2, LucideInfo, LucideX],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-toast-host.component.html',
  styleUrl: './ib-toast-host.component.css',
})
export class IbToastHostComponent {
  protected readonly toasts = inject(IbToastService);
  readonly closeLabel = input('');

  protected triggerAction(toast: IbToastMessage): void {
    toast.action?.onClick();
    this.toasts.dismiss(toast.id);
  }
}
