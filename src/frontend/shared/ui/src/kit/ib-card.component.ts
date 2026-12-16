import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'ib-card',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-card.component.html',
})
export class IbCardComponent {
  readonly eyebrow = input('');
  readonly title = input('');
  readonly subtitle = input('');
  readonly compact = input(false);
}
