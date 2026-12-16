import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/**
 * A registration number shown as a number plate: always capitals, whatever case it was typed or stored in.
 */
@Component({
  selector: 'app-plate',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'garage-plate',
    translate: 'no',
    '[class.garage-plate--lg]': "size() === 'lg'",
  },
  templateUrl: './plate.component.html',
})
export class PlateComponent {
  readonly value = input<string | null | undefined>('');
  readonly size = input<'md' | 'lg'>('md');

  protected readonly text = computed(() => (this.value() ?? '').toLocaleUpperCase('en-IN'));
}
