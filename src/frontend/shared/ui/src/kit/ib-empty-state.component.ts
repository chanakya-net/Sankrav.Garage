import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { LucideDynamicIcon, type LucideIconData } from '@lucide/angular';

@Component({
  selector: 'ib-empty-state',
  standalone: true,
  imports: [LucideDynamicIcon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-empty-state.component.html',
})
export class IbEmptyStateComponent {
  readonly title = input('');
  readonly description = input('');
  readonly icon = input<LucideIconData | null>(null);
}
