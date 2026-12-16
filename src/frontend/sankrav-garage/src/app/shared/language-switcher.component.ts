import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideGlobe } from '@lucide/angular';
import { IbSelectComponent, type IbSelectOption } from '@sankrav.garage/ui';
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
  imports: [TranslocoPipe, LucideGlobe, IbSelectComponent],
  templateUrl: './language-switcher.component.html',
})
export class LanguageSwitcherComponent {
  protected readonly localization = inject(LocalizationService);
  /** Each language in its own script, so a person who cannot read English still finds theirs. */
  protected readonly options: readonly IbSelectOption<SupportedLanguage>[] = SUPPORTED_LANGUAGES.map((lang) => ({
    value: lang,
    label: NATIVE_LANGUAGE_NAMES[lang],
  }));

  protected onSelect(value: string): void {
    if (isSupportedLanguage(value)) {
      void this.localization.setLanguage(value);
    }
  }
}
