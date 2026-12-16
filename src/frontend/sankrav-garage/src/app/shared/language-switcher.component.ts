import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideGlobe } from '@lucide/angular';
import {
  NATIVE_LANGUAGE_NAMES,
  SUPPORTED_LANGUAGES,
  type SupportedLanguage,
  isSupportedLanguage,
} from '../core/i18n/language.constants';
import { LocalizationService } from '../core/i18n/localization.service';

@Component({
  selector: 'app-language-switcher',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, LucideGlobe],
  template: `
    <div class="ib-lang-pick">
      <svg lucideGlobe [size]="15" aria-hidden="true"></svg>
      <select
        [attr.aria-label]="'app.languageLabel' | transloco"
        [value]="localization.currentLanguage()"
        (change)="onChange($event)">
        @for (lang of languages; track lang) {
          <option [value]="lang" [selected]="lang === localization.currentLanguage()">
            {{ names[lang] }}
          </option>
        }
      </select>
    </div>
  `,
})
export class LanguageSwitcherComponent {
  protected readonly localization = inject(LocalizationService);
  protected readonly languages = SUPPORTED_LANGUAGES;
  protected readonly names: Readonly<Record<SupportedLanguage, string>> = NATIVE_LANGUAGE_NAMES;

  protected onChange(event: Event): void {
    const target = event.target as HTMLSelectElement | null;
    const value = target?.value;
    if (isSupportedLanguage(value)) {
      void this.localization.setLanguage(value);
    }
  }
}
