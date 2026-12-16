import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { LucideCheck, LucideChevronDown } from '@lucide/angular';
import { BrnPopover, BrnPopoverContent } from '@spartan-ng/brain/popover';
import {
  BrnSelect,
  BrnSelectContent,
  BrnSelectItem,
  BrnSelectList,
  BrnSelectTrigger,
  BrnSelectValue,
} from '@spartan-ng/brain/select';

export interface IbSelectOption<T = string | number> {
  readonly label: string;
  readonly value: T;
}

@Component({
  selector: 'ib-select',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    BrnPopover,
    BrnPopoverContent,
    BrnSelect,
    BrnSelectContent,
    BrnSelectItem,
    BrnSelectList,
    BrnSelectTrigger,
    BrnSelectValue,
    LucideCheck,
    LucideChevronDown,
  ],
  templateUrl: './ib-select.component.html',
  styleUrl: './ib-select.component.css',
})
export class IbSelectComponent<T = string | number> {
  readonly options = input.required<readonly IbSelectOption<T>[]>();
  readonly value = input<T | null>(null);
  readonly size = input<'sm' | 'md'>('md');
  readonly disabled = input(false);
  readonly triggerId = input('');
  readonly ariaLabel = input('');
  readonly align = input<'start' | 'center' | 'end'>('start');

  readonly valueChange = output<T>();

  readonly resolveLabel = (candidate: T): string => {
    const match = this.options().find((option) => Object.is(option.value, candidate));
    return match ? match.label : String(candidate ?? '');
  };

  onSelected(nextValue: T | null | undefined): void {
    if (nextValue === null || nextValue === undefined || Object.is(nextValue, this.value())) {
      return;
    }
    this.valueChange.emit(nextValue);
  }
}
