import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

export type IbTagTone = 'neutral' | 'primary' | 'success' | 'warn' | 'danger' | 'info';

@Component({
  selector: 'ib-tag',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '[class]': 'hostClass()',
  },
  templateUrl: './ib-tag.component.html',
})
export class IbTagComponent {
  readonly tone = input<IbTagTone>('neutral');
  readonly dot = input(false);

  readonly hostClass = computed(() => {
    const tone = this.tone();
    return tone === 'neutral' ? 'ib-tag' : `ib-tag ib-tag--${tone}`;
  });
}
