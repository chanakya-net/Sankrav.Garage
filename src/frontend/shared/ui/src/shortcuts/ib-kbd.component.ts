import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';

import { IbShortcutRegistryService, formatShortcutToken } from './ib-shortcut-registry.service';

@Component({
  selector: 'ib-kbd',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'ib-kbd-group',
    'aria-hidden': 'true',
  },
  templateUrl: './ib-kbd.component.html',
})
export class IbKbdComponent {
  private readonly registry = inject(IbShortcutRegistryService);
  readonly keys = input.required<string | readonly string[]>();

  readonly tokens = computed<readonly string[]>(() => {
    const raw = this.keys();
    const parts = Array.isArray(raw)
      ? raw
      : String(raw)
          .split('+')
          .map((part) => part.trim())
          .filter((part) => part.length > 0);
    return parts.map((part) => formatShortcutToken(part, this.registry.isMac));
  });
}
