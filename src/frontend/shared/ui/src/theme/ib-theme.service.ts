import { DOCUMENT } from '@angular/common';
import { DestroyRef, InjectionToken, Injectable, computed, inject, signal } from '@angular/core';

export type IbThemePreference = 'system' | 'light' | 'dark';
export type IbResolvedTheme = 'light' | 'dark';
export type IbThemeAppId = 'garage' | 'merchant' | 'licensing';

export const IB_PALETTES = /* @__PURE__ */ Object.freeze([
  /* @__PURE__ */ Object.freeze({ id: 'ib-default', name: 'IB-Default' } as const),
  /* @__PURE__ */ Object.freeze({ id: 'indigo-ink', name: 'Indigo Ink' } as const),
  /* @__PURE__ */ Object.freeze({ id: 'cobalt', name: 'Cobalt' } as const),
  /* @__PURE__ */ Object.freeze({ id: 'graphite', name: 'Graphite' } as const),
  /* @__PURE__ */ Object.freeze({ id: 'lagoon', name: 'Lagoon' } as const),
] as const);

export type IbPaletteDefinition = (typeof IB_PALETTES)[number];
export type IbPaletteId = IbPaletteDefinition['id'];

export const IB_DEFAULT_PALETTE: IbPaletteId = 'ib-default';
export const IB_THEME_STORAGE_KEY = 'intelibill.theme.v1';
export const IB_THEME_APP_ID = /* @__PURE__ */ new InjectionToken<IbThemeAppId>('IB_THEME_APP_ID');

// Match tokens.css and the head bootstrap without depending on stylesheet load order.
const PALETTE_CANVASES: Record<IbPaletteId, Record<IbResolvedTheme, string>> = {
  'ib-default': { light: '#f7f7f5', dark: '#0f1115' },
  'indigo-ink': { light: '#f1f2f7', dark: '#1a1b29' },
  cobalt: { light: '#edf2fc', dark: '#10192b' },
  graphite: { light: '#eaecef', dark: '#121315' },
  lagoon: { light: '#e4f2f1', dark: '#0c2024' },
};
const PALETTE_IDS: ReadonlySet<string> = /* @__PURE__ */ new Set(
  IB_PALETTES.map((entry) => entry.id),
);

export function ibPaletteStorageKey(appId: IbThemeAppId): string {
  return `intelibill.${appId}.palette.v1`;
}

function isThemePreference(value: unknown): value is IbThemePreference {
  return value === 'system' || value === 'light' || value === 'dark';
}

function isPaletteId(value: unknown): value is IbPaletteId {
  return typeof value === 'string' && PALETTE_IDS.has(value);
}

@Injectable({ providedIn: 'root' })
export class IbThemeService {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly appId = inject(IB_THEME_APP_ID, { optional: true });
  private readonly paletteStorageKey = this.appId ? ibPaletteStorageKey(this.appId) : null;

  private readonly preferenceSignal = signal<IbThemePreference>(this.readStoredPreference());
  private readonly paletteSignal = signal<IbPaletteId>(this.readStoredPalette());
  private readonly systemDarkSignal = signal<boolean>(this.readSystemDark());

  readonly paletteEnabled = this.appId !== null;
  readonly preference = this.preferenceSignal.asReadonly();
  readonly palette = this.paletteSignal.asReadonly();
  readonly resolvedTheme = computed<IbResolvedTheme>(() => {
    const pref = this.preferenceSignal();
    if (pref === 'system') {
      return this.systemDarkSignal() ? 'dark' : 'light';
    }
    return pref;
  });
  readonly isDark = computed(() => this.resolvedTheme() === 'dark');

  constructor() {
    this.applyTheme(this.resolvedTheme(), this.paletteSignal());
    this.listenToSystemChanges();
    this.listenToStorageChanges();
  }

  setPreference(preference: IbThemePreference): void {
    const next = isThemePreference(preference) ? preference : 'system';
    this.preferenceSignal.set(next);
    this.persistPreference(next);
    this.applyTheme(this.resolvedTheme(), this.paletteSignal());
  }

  setPalette(palette: IbPaletteId): void {
    const next: IbPaletteId = isPaletteId(palette) ? palette : IB_DEFAULT_PALETTE;
    this.paletteSignal.set(next);
    this.persistPalette(next);
    this.applyTheme(this.resolvedTheme(), next);
  }

  cyclePreference(): IbThemePreference {
    const current = this.preferenceSignal();
    const next: IbThemePreference = current === 'system' ? 'light' : current === 'light' ? 'dark' : 'system';
    this.setPreference(next);
    return next;
  }

  private tryReadStorageItem(key: string): { readonly readable: boolean; readonly value: string | null } {
    try {
      const storage = this.document.defaultView?.localStorage;
      if (!storage) {
        return { readable: false, value: null };
      }
      return { readable: true, value: storage.getItem(key) };
    } catch {
      return { readable: false, value: null };
    }
  }

  private readStoredPreference(): IbThemePreference {
    const result = this.tryReadStorageItem(IB_THEME_STORAGE_KEY);
    return result.readable && isThemePreference(result.value) ? result.value : 'system';
  }

  private readStoredPalette(): IbPaletteId {
    if (!this.paletteStorageKey) {
      return IB_DEFAULT_PALETTE;
    }
    const result = this.tryReadStorageItem(this.paletteStorageKey);
    return result.readable && isPaletteId(result.value) ? result.value : IB_DEFAULT_PALETTE;
  }

  private persistPreference(preference: IbThemePreference): void {
    try {
      this.document.defaultView?.localStorage?.setItem(IB_THEME_STORAGE_KEY, preference);
    } catch {
      // Ignore private browsing or disabled storage.
    }
  }

  private persistPalette(palette: IbPaletteId): void {
    if (!this.paletteStorageKey) {
      return;
    }
    try {
      this.document.defaultView?.localStorage?.setItem(this.paletteStorageKey, palette);
    } catch {
      // Keep the in-memory palette when storage is blocked or full.
    }
  }

  private readSystemDark(): boolean {
    const win = this.document.defaultView;
    if (!win || typeof win.matchMedia !== 'function') {
      return false;
    }
    return win.matchMedia('(prefers-color-scheme: dark)').matches;
  }

  private listenToSystemChanges(): void {
    const win = this.document.defaultView;
    if (!win || typeof win.matchMedia !== 'function') {
      return;
    }
    const query = win.matchMedia('(prefers-color-scheme: dark)');
    const handler = (event: MediaQueryListEvent) => {
      this.systemDarkSignal.set(event.matches);
      this.applyTheme(this.resolvedTheme(), this.paletteSignal());
    };
    query.addEventListener('change', handler);
    this.destroyRef.onDestroy(() => query.removeEventListener('change', handler));
  }

  private listenToStorageChanges(): void {
    const win = this.document.defaultView;
    if (!win) {
      return;
    }
    const handler = (event: StorageEvent) => {
      if (this.isForeignStorageArea(win, event)) {
        return;
      }
      this.reconcileStorageEvent(event.key);
    };
    win.addEventListener('storage', handler);
    this.destroyRef.onDestroy(() => win.removeEventListener('storage', handler));
  }

  private reconcileStorageEvent(key: string | null): void {
    if (key === null) {
      const preferenceUpdated = this.syncPreferenceFromStorage();
      const paletteUpdated = this.syncPaletteFromStorage();
      if (preferenceUpdated || paletteUpdated) {
        this.applyTheme(this.resolvedTheme(), this.paletteSignal());
      }
      return;
    }
    if (key === IB_THEME_STORAGE_KEY) {
      if (this.syncPreferenceFromStorage()) {
        this.applyTheme(this.resolvedTheme(), this.paletteSignal());
      }
      return;
    }
    if (this.paletteStorageKey && key === this.paletteStorageKey && this.syncPaletteFromStorage()) {
      this.applyTheme(this.resolvedTheme(), this.paletteSignal());
    }
  }

  private syncPreferenceFromStorage(): boolean {
    const result = this.tryReadStorageItem(IB_THEME_STORAGE_KEY);
    if (!result.readable) {
      return false;
    }
    const next: IbThemePreference = isThemePreference(result.value) ? result.value : 'system';
    this.preferenceSignal.set(next);
    return true;
  }

  private syncPaletteFromStorage(): boolean {
    if (!this.paletteStorageKey) {
      return false;
    }
    const result = this.tryReadStorageItem(this.paletteStorageKey);
    if (!result.readable) {
      return false;
    }
    const next: IbPaletteId = isPaletteId(result.value) ? result.value : IB_DEFAULT_PALETTE;
    this.paletteSignal.set(next);
    return true;
  }

  private isForeignStorageArea(win: Window, event: StorageEvent): boolean {
    if (event.storageArea === null) {
      return false;
    }
    try {
      return event.storageArea !== win.localStorage;
    } catch {
      return true;
    }
  }

  private applyTheme(resolved: IbResolvedTheme, palette: IbPaletteId): void {
    const root = this.document.documentElement;
    if (!root) {
      return;
    }
    root.dataset['theme'] = resolved;
    root.dataset['palette'] = palette;
    root.classList.toggle('dark', resolved === 'dark');
    root.style.colorScheme = resolved;
    const themeColor = PALETTE_CANVASES[palette][resolved];
    root.style.setProperty('--ib-startup-canvas', themeColor);
    const meta = this.document.querySelector('meta[name="theme-color"]:not([media])');
    if (meta) {
      meta.setAttribute('content', themeColor);
    }
  }
}
