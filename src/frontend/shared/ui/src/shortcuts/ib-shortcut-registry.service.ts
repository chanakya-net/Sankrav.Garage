import { DOCUMENT } from '@angular/common';
import { DestroyRef, Injectable, NgZone, computed, inject, signal } from '@angular/core';

import type { IbCommandItem, IbShortcutEntry, IbShortcutGroupView } from './ib-shortcut.models';

interface ParsedCombo {
  key: string;
  mod: boolean;
  ctrl: boolean;
  alt: boolean;
  shift: boolean;
}

function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) {
    return false;
  }
  const tag = target.tagName;
  if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') {
    return true;
  }
  return target.isContentEditable || target.closest('[contenteditable="true"]') !== null;
}

function parseCombo(combo: string): ParsedCombo {
  const parts = combo
    .split('+')
    .map((part) => part.trim())
    .filter((part) => part.length > 0);
  let mod = false;
  let ctrl = false;
  let alt = false;
  let shift = false;
  let key = '';

  for (const part of parts) {
    const lower = part.toLowerCase();
    if (['mod', 'cmd', 'meta'].includes(lower)) {
      mod = true;
    } else if (['ctrl', 'control'].includes(lower)) {
      ctrl = true;
    } else if (['alt', 'option'].includes(lower)) {
      alt = true;
    } else if (lower === 'shift') {
      shift = true;
    } else {
      key = lower;
    }
  }
  return { key, mod, ctrl, alt, shift };
}

function defaultDisplayKeys(combo: string, isMac: boolean): string[] {
  return combo
    .split('+')
    .map((part) => part.trim())
    .filter((part) => part.length > 0)
    .map((part) => formatShortcutToken(part, isMac));
}

export function formatShortcutToken(token: string, isMac: boolean): string {
  const lower = token.toLowerCase();
  if (['mod', 'cmd', 'meta'].includes(lower)) {
    return isMac ? '⌘' : 'Ctrl';
  }
  if (['ctrl', 'control'].includes(lower)) {
    return isMac ? '⌃' : 'Ctrl';
  }
  if (lower === 'escape' || lower === 'esc') {
    return 'Esc';
  }
  if (lower === 'enter') {
    return '↵';
  }
  if (['alt', 'option'].includes(lower)) {
    return isMac ? '⌥' : 'Alt';
  }
  if (lower === 'shift') {
    return isMac ? '⇧' : 'Shift';
  }
  return token.length === 1 ? token.toUpperCase() : token;
}

function matchesPhysicalKey(event: KeyboardEvent, targetKey: string): boolean {
  const code = event.code;
  if (!code) {
    return false;
  }
  if (targetKey.length === 1 && targetKey >= 'a' && targetKey <= 'z') {
    return code === `Key${targetKey.toUpperCase()}`;
  }
  if (targetKey.length === 1 && targetKey >= '0' && targetKey <= '9') {
    return code === `Digit${targetKey}`;
  }
  if (/^f([1-9]|1[0-2])$/.test(targetKey)) {
    return code.toLowerCase() === targetKey;
  }
  return false;
}

function matchesEvent(event: KeyboardEvent, parsed: ParsedCombo, isMac: boolean): boolean {
  const eventKey = event.key.toLowerCase();
  const keyMatches =
    eventKey === parsed.key ||
    (parsed.key === '?' && event.key === '?') ||
    (parsed.key === '/' && event.key === '/') ||
    matchesPhysicalKey(event, parsed.key);
  if (!keyMatches) {
    return false;
  }
  return matchesModifiers(event, parsed, isMac);
}

function matchesModifiers(event: KeyboardEvent, parsed: ParsedCombo, isMac: boolean): boolean {
  const modPressed = isMac ? event.metaKey : event.ctrlKey;
  if (parsed.mod !== modPressed) {
    return false;
  }
  if (!parsed.mod && parsed.ctrl !== event.ctrlKey) {
    return false;
  }
  if (!parsed.mod && isMac && event.metaKey) {
    return false;
  }
  if (parsed.alt !== event.altKey) {
    return false;
  }
  if (parsed.key !== '?' && parsed.shift !== event.shiftKey) {
    return false;
  }
  return true;
}

@Injectable({ providedIn: 'root' })
export class IbShortcutRegistryService {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly ngZone = inject(NgZone, { optional: true });

  private readonly entriesSignal = signal<IbShortcutEntry[]>([]);
  private readonly commandsSignal = signal<IbCommandItem[]>([]);
  private readonly paletteOpenSignal = signal(false);
  private readonly cheatsheetOpenSignal = signal(false);

  readonly isMac = this.detectMac();
  readonly paletteOpen = this.paletteOpenSignal.asReadonly();
  readonly cheatsheetOpen = this.cheatsheetOpenSignal.asReadonly();
  readonly commands = this.commandsSignal.asReadonly();

  readonly groupedShortcuts = computed<IbShortcutGroupView[]>(() => {
    const grouped = new Map<string, IbShortcutGroupView['items']>();
    for (const entry of this.entriesSignal()) {
      const list = grouped.get(entry.group) ?? [];
      list.push({
        id: entry.id,
        label: entry.label,
        displayKeys: entry.displayKeys ?? defaultDisplayKeys(entry.keys, this.isMac),
      });
      grouped.set(entry.group, list);
    }
    return Array.from(grouped.entries()).map(([group, items]) => ({ group, items }));
  });

  constructor() {
    this.attachListener();
  }

  formatCombo(combo: string): string[] {
    return defaultDisplayKeys(combo, this.isMac);
  }

  register(entry: IbShortcutEntry): () => void {
    this.entriesSignal.update((current) => [...current.filter((item) => item.id !== entry.id), entry]);
    return () => {
      this.entriesSignal.update((current) => current.filter((item) => item.id !== entry.id));
    };
  }

  registerMany(entries: IbShortcutEntry[], destroyRef?: DestroyRef): () => void {
    const cleanups = entries.map((entry) => this.register(entry));
    const unregisterAll = () => {
      for (const cleanup of cleanups) {
        cleanup();
      }
    };
    if (destroyRef) {
      destroyRef.onDestroy(unregisterAll);
    }
    return unregisterAll;
  }

  registerCommands(items: IbCommandItem[], destroyRef?: DestroyRef): () => void {
    const ids = new Set(items.map((item) => item.id));
    this.commandsSignal.update((current) => [...current.filter((item) => !ids.has(item.id)), ...items]);
    const unregisterAll = () => {
      this.commandsSignal.update((current) => current.filter((item) => !ids.has(item.id)));
    };
    if (destroyRef) {
      destroyRef.onDestroy(unregisterAll);
    }
    return unregisterAll;
  }

  openPalette(): void {
    this.cheatsheetOpenSignal.set(false);
    this.paletteOpenSignal.set(true);
  }

  closePalette(): void {
    this.paletteOpenSignal.set(false);
  }

  togglePalette(): void {
    if (this.paletteOpenSignal()) {
      this.closePalette();
    } else {
      this.openPalette();
    }
  }

  openCheatsheet(): void {
    this.paletteOpenSignal.set(false);
    this.cheatsheetOpenSignal.set(true);
  }

  closeCheatsheet(): void {
    this.cheatsheetOpenSignal.set(false);
  }

  toggleCheatsheet(): void {
    if (this.cheatsheetOpenSignal()) {
      this.closeCheatsheet();
    } else {
      this.openCheatsheet();
    }
  }

  private detectMac(): boolean {
    const nav = this.document.defaultView?.navigator;
    if (!nav) {
      return false;
    }
    return /Mac|iPhone|iPad|iPod/i.test(nav.platform || nav.userAgent || '');
  }

  private attachListener(): void {
    const win = this.document.defaultView;
    if (!win) {
      return;
    }
    const handler = (event: KeyboardEvent) => this.handleKeydown(event);
    win.addEventListener('keydown', handler, { capture: true });
    this.destroyRef.onDestroy(() => win.removeEventListener('keydown', handler, { capture: true }));
  }

  private handleKeydown(event: KeyboardEvent): void {
    if (event.defaultPrevented) {
      return;
    }
    const inInput = isEditableTarget(event.target);

    if (matchesEvent(event, parseCombo('Mod+K'), this.isMac)) {
      event.preventDefault();
      event.stopPropagation();
      this.runInZone(() => this.togglePalette());
      return;
    }

    if (event.key === 'Escape') {
      if (this.paletteOpenSignal()) {
        event.preventDefault();
        event.stopPropagation();
        this.runInZone(() => this.closePalette());
        return;
      }
      if (this.cheatsheetOpenSignal()) {
        event.preventDefault();
        event.stopPropagation();
        this.runInZone(() => this.closeCheatsheet());
        return;
      }
    }

    if (!inInput && event.key === '?' && !event.ctrlKey && !event.metaKey && !event.altKey) {
      event.preventDefault();
      event.stopPropagation();
      this.runInZone(() => this.toggleCheatsheet());
      return;
    }

    if (this.paletteOpenSignal() || this.cheatsheetOpenSignal()) {
      return;
    }

    this.runMatchingShortcut(event, inInput);
  }

  private runMatchingShortcut(event: KeyboardEvent, inInput: boolean): void {
    const entries = this.entriesSignal();
    for (let index = entries.length - 1; index >= 0; index -= 1) {
      const entry = entries[index];
      const parsed = parseCombo(entry.keys);
      const isFunctionKey = /^f([1-9]|1[0-2])$/.test(parsed.key);
      const allowedHere = entry.allowInInputs || parsed.mod || parsed.alt || parsed.ctrl || isFunctionKey;
      if (inInput && !allowedHere) {
        continue;
      }
      if (!matchesEvent(event, parsed, this.isMac)) {
        continue;
      }
      if (entry.enabled && !entry.enabled()) {
        continue;
      }
      event.preventDefault();
      event.stopPropagation();
      this.runInZone(() => entry.run());
      return;
    }
  }

  private runInZone(fn: () => void): void {
    if (this.ngZone) {
      this.ngZone.run(fn);
    } else {
      fn();
    }
  }
}
