import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import {
  BrnAlertDialog,
  BrnAlertDialogContent,
  BrnAlertDialogDescription,
  BrnAlertDialogOverlay,
  BrnAlertDialogTitle,
} from '@spartan-ng/brain/alert-dialog';

import { IbButtonDirective } from './ib-button.directive';
import { IbConfirmService } from './ib-confirm-dialog.service';

@Component({
  selector: 'ib-confirm-host',
  standalone: true,
  imports: [
    BrnAlertDialog,
    BrnAlertDialogContent,
    BrnAlertDialogDescription,
    BrnAlertDialogOverlay,
    BrnAlertDialogTitle,
    IbButtonDirective,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-confirm-host.component.html',
})
export class IbConfirmHostComponent {
  protected readonly confirmService = inject(IbConfirmService);

  onAlertClosed(): void {
    if (this.confirmService.active()) {
      this.confirmService.respond(false);
    }
  }
}
