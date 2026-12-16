import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'ib-page-header',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-page-header.component.html',
})
export class IbPageHeaderComponent {
  readonly eyebrow = input('');
  readonly title = input.required<string>();
  readonly subtitle = input('');
}
