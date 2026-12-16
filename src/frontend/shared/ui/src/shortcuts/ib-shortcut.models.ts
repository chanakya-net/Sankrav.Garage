import type { LucideIconData } from '@lucide/angular';

export interface IbShortcutEntry {
  id: string;
  /** Key combo string, e.g. "Mod+K", "F2", "Alt+N", "/", "?", "Escape", "Shift+S". */
  keys: string;
  /** Display tokens rendered in <ib-kbd>, e.g. ["⌘", "K"] or ["F2"]. */
  displayKeys?: string[];
  label: string;
  group: string;
  /** When true, fires even if focus is inside an input, textarea, or select. */
  allowInInputs?: boolean;
  /** Optional guard evaluated before running. */
  enabled?: () => boolean;
  run: () => void;
}

export interface IbCommandItem {
  id: string;
  label: string;
  group: string;
  keywords?: string[];
  shortcut?: string[];
  icon?: LucideIconData;
  badge?: string;
  run: () => void;
}

export interface IbShortcutGroupView {
  group: string;
  items: {
    id: string;
    label: string;
    displayKeys: string[];
  }[];
}
