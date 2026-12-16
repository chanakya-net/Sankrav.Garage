import fs from 'node:fs';
import path from 'node:path';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideTransloco, translocoConfig } from '@jsverse/transloco';
import {
  DEFAULT_LANGUAGE,
  NATIVE_LANGUAGE_NAMES,
  SUPPORTED_LANGUAGES,
  isSupportedLanguage,
} from './language.constants';
import { LocalizationService } from './localization.service';
import { TranslocoHttpLoader } from './transloco-http.loader';

function flattenKeys(obj: Record<string, unknown>, prefix = ''): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [key, value] of Object.entries(obj)) {
    const full = prefix ? `${prefix}.${key}` : key;
    if (typeof value === 'string') {
      out[full] = value;
    } else if (value && typeof value === 'object') {
      Object.assign(out, flattenKeys(value as Record<string, unknown>, full));
    }
  }
  return out;
}

describe('i18n 9-language pack & LocalizationService', () => {
  const i18nDir = path.resolve(process.cwd(), 'public/assets/i18n');

  it('ships all 9 languages matching IntelliBill with exact key parity and native translations', () => {
    expect(SUPPORTED_LANGUAGES).toEqual([
      'en-IN', 'hi-IN', 'ta-IN', 'te-IN', 'bn-IN', 'ml-IN', 'kn-IN', 'mr-IN', 'gu-IN',
    ]);

    const enRaw = JSON.parse(fs.readFileSync(path.join(i18nDir, 'en-IN.json'), 'utf8')) as Record<string, unknown>;
    const enFlat = flattenKeys(enRaw);
    const enKeys = Object.keys(enFlat).sort();

    for (const lang of SUPPORTED_LANGUAGES) {
      expect(NATIVE_LANGUAGE_NAMES[lang]).toBeTruthy();
      expect(isSupportedLanguage(lang)).toBe(true);

      const filePath = path.join(i18nDir, `${lang}.json`);
      expect(fs.existsSync(filePath)).toBe(true);
      const flat = flattenKeys(JSON.parse(fs.readFileSync(filePath, 'utf8')) as Record<string, unknown>);
      expect(Object.keys(flat).sort()).toEqual(enKeys);

      for (const [k, v] of Object.entries(flat)) {
        expect(v.trim().length, `Empty value for ${lang}:${k}`).toBeGreaterThan(0);
        if (lang !== 'en-IN') {
          expect(v, `Untranslated English value at ${lang}:${k}`).not.toBe(enFlat[k]);
        }
      }
    }

    expect(isSupportedLanguage('fr-FR')).toBe(false);
    expect(isSupportedLanguage(null)).toBe(false);
  });

  it('initializes and switches languages while persisting and updating document lang', async () => {
    globalThis.localStorage?.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTransloco({
          config: translocoConfig({
            availableLangs: [...SUPPORTED_LANGUAGES],
            defaultLang: DEFAULT_LANGUAGE,
            fallbackLang: DEFAULT_LANGUAGE,
          }),
          loader: TranslocoHttpLoader,
        }),
      ],
    });

    const service = TestBed.inject(LocalizationService);
    const http = TestBed.inject(HttpTestingController);

    const initPromise = service.initialize();
    const req1 = http.expectOne('assets/i18n/en-IN.json');
    expect(req1.request.headers.get('Cache-Control')).toBe('no-cache');
    req1.flush({ app: { name: 'Sankrav Garage' } });
    await initPromise;
    expect(service.currentLanguage()).toBe('en-IN');
    expect(document.documentElement.lang).toBe('en-IN');

    const switchPromise = service.setLanguage('hi-IN');
    http.expectOne('assets/i18n/hi-IN.json').flush({ app: { name: 'संक्रव गैराज' } });
    await switchPromise;
    expect(service.currentLanguage()).toBe('hi-IN');
    expect(document.documentElement.lang).toBe('hi-IN');
    expect(globalThis.localStorage?.getItem('sg.language')).toBe('hi-IN');
    http.verify();
  });
});
