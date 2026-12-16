import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';

import { IbDialogComponent } from '../kit/ib-dialog.component';
import { IbKbdComponent } from './ib-kbd.component';
import { IbShortcutRegistryService } from './ib-shortcut-registry.service';

@Component({
  selector: 'ib-shortcuts-dialog',
  standalone: true,
  imports: [IbDialogComponent, IbKbdComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-shortcuts-dialog.component.html',
})
export class IbShortcutsDialogComponent {
  protected readonly registry = inject(IbShortcutRegistryService);

  readonly title = input('');
  readonly subtitle = input('');
  readonly closeLabel = input('');
  readonly emptyLabel = input('');
}
