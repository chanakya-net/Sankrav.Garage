import { OverlayPositionBuilder } from '@angular/cdk/overlay';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal } from '@angular/core';
import { LucideDynamicIcon, LucideSearch, LucideX } from '@lucide/angular';
import {
  BrnCommand,
  BrnCommandEmpty,
  BrnCommandGroup,
  BrnCommandInput,
  BrnCommandItem,
  BrnCommandList,
} from '@spartan-ng/brain/command';
import { BrnDialog, BrnDialogClose, BrnDialogContent, BrnDialogOverlay } from '@spartan-ng/brain/dialog';

import { IbKbdComponent } from './ib-kbd.component';
import type { IbCommandItem } from './ib-shortcut.models';
import { IbShortcutRegistryService } from './ib-shortcut-registry.service';

interface CommandGroup {
  group: string;
  items: IbCommandItem[];
}

@Component({
  selector: 'ib-command-palette',
  standalone: true,
  imports: [
    BrnCommand,
    BrnCommandEmpty,
    BrnCommandGroup,
    BrnCommandInput,
    BrnCommandItem,
    BrnCommandList,
    BrnDialog,
    BrnDialogClose,
    BrnDialogContent,
    BrnDialogOverlay,
    IbKbdComponent,
    LucideDynamicIcon,
    LucideSearch,
    LucideX,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ib-command-palette.component.html',
})
export class IbCommandPaletteComponent {
  protected readonly registry = inject(IbShortcutRegistryService);
  private readonly positionBuilder = inject(OverlayPositionBuilder);

  readonly ariaLabel = input('');
  readonly placeholder = input('');
  readonly emptyLabel = input('');
  readonly closeLabel = input('');
  readonly hintSelect = input('');
  readonly hintClose = input('');

  readonly search = signal('');

  readonly positionStrategy = this.positionBuilder.global().centerHorizontally().top('min(10vh, 5rem)');

  readonly groupedCommands = computed<CommandGroup[]>(() => {
    const map = new Map<string, IbCommandItem[]>();
    for (const item of this.registry.commands()) {
      const bucket = map.get(item.group) ?? [];
      bucket.push(item);
      map.set(item.group, bucket);
    }
    return Array.from(map.entries()).map(([group, items]) => ({ group, items }));
  });

  constructor() {
    effect(() => {
      if (this.registry.paletteOpen()) {
        this.search.set('');
      }
    });
  }

  searchValue(item: IbCommandItem): string {
    return [item.label, item.group, ...(item.keywords ?? [])].join(' ');
  }

  execute(item: IbCommandItem): void {
    this.registry.closePalette();
    item.run();
  }

  onDialogClosed(): void {
    if (this.registry.paletteOpen()) {
      this.registry.closePalette();
    }
  }
}
