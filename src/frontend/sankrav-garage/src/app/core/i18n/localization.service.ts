import { DOCUMENT } from '@angular/common';
import { Injectable, inject, signal } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { firstValueFrom } from 'rxjs';
import {
  DEFAULT_LANGUAGE,
  type SupportedLanguage,
  isSupportedLanguage,
} from './language.constants';

const STORAGE_KEY = 'sg.language';

@Injectable({ providedIn: 'root' })
export class LocalizationService {
  private readonly transloco = inject(TranslocoService);
  private readonly document = inject(DOCUMENT);

  private readonly languageSignal = signal<SupportedLanguage>(DEFAULT_LANGUAGE);
  readonly currentLanguage = this.languageSignal.asReadonly();

  async initialize(): Promise<void> {
    const saved = this.readStoredLanguage();
    await this.setLanguage(saved);
  }

  async setLanguage(lang: SupportedLanguage): Promise<void> {
    await firstValueFrom(this.transloco.load(lang));
    this.transloco.setActiveLang(lang);
    this.languageSignal.set(lang);
    this.document.documentElement.lang = lang;
    this.writeStoredLanguage(lang);
  }

  private readStoredLanguage(): SupportedLanguage {
    try {
      const value = globalThis.localStorage?.getItem(STORAGE_KEY);
      return isSupportedLanguage(value) ? value : DEFAULT_LANGUAGE;
    } catch {
      return DEFAULT_LANGUAGE;
    }
  }

  private writeStoredLanguage(lang: SupportedLanguage): void {
    try {
      globalThis.localStorage?.setItem(STORAGE_KEY, lang);
    } catch {
      // Ignore storage quota or private-mode restrictions.
    }
  }
}
