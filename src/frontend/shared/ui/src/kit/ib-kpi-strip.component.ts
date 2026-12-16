import { ChangeDetectionStrategy, Component, input } from '@angular/core';

export type IbKpiTone = 'neutral' | 'primary' | 'success' | 'warn' | 'danger';

export interface IbKpiItem {
  id: string;
  label: string;
  value: string;
  meta?: string;
  tone?: IbKpiTone;
}

@Component({
  selector: 'ib-kpi-strip',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-kpi-strip.component.html',
})
export class IbKpiStripComponent {
  readonly items = input.required<readonly IbKpiItem[]>();
  readonly ariaLabel = input('');
}
