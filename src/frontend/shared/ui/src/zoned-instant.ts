import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/** `minute` stops at minutes; `second` adds seconds; `exact` adds seconds and every recorded sub-second digit. */
export type ZonedInstantPrecision = 'minute' | 'second' | 'exact';

export interface ZonedInstantOptions {
  /** BCP 47 locale chosen by the calling app (its active language), never the browser default. */
  readonly locale: string;
  /** IANA zone the instant is shown in, for example `Asia/Kolkata` or `UTC`. */
  readonly timeZone: string;
  /** Short zone name appended to the text, for example `IST` or `UTC`. */
  readonly zoneLabel: string;
  readonly precision?: ZonedInstantPrecision;
  /** Drop trailing zeros from the recorded fraction (and the dot when nothing remains). */
  readonly trimFraction?: boolean;
}

const sourceFraction = /T\d{2}:\d{2}:\d{2}\.(\d+)/;

/**
 * Formats an ISO instant as `day month year, hh:mm[:ss[.fraction]] ZONE` in the given locale and zone, 24-hour.
 * A browser Date keeps only milliseconds, so sub-second digits are copied from the source text, written in the
 * locale's numbering system. Returns null for a missing or unparseable value so callers can say which it was.
 */
export function formatZonedInstant(value: string | null | undefined, options: ZonedInstantOptions): string | null {
  if (!value) return null;
  const parsed = new Date(value);
  if (Number.isNaN(parsed.getTime())) return null;
  const precision = options.precision ?? 'minute';
  // Some CLDR releases default bn-IN to Latin numerals. Billing consistently uses Bengali glyphs.
  const numberingSystem = options.locale === 'bn-IN' ? 'beng' : undefined;
  const formatter = new Intl.DateTimeFormat(options.locale, {
    timeZone: options.timeZone, numberingSystem, day: 'numeric', month: 'short', year: 'numeric',
    hour: '2-digit', minute: '2-digit', second: precision === 'minute' ? undefined : '2-digit', hourCycle: 'h23',
  });
  const parts = formatter.formatToParts(parsed);
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find(item => item.type === type)?.value ?? '';
  const seconds = precision === 'minute' ? '' : `:${part('second')}${exactFraction(value, precision, options, numberingSystem)}`;
  return `${part('day')} ${part('month')} ${part('year')}, ${part('hour')}:${part('minute')}${seconds} ${options.zoneLabel}`;
}

function exactFraction(value: string, precision: ZonedInstantPrecision, options: ZonedInstantOptions,
  numberingSystem: string | undefined): string {
  if (precision !== 'exact') return '';
  const raw = sourceFraction.exec(value)?.[1] ?? '';
  const digits = options.trimFraction ? withoutTrailingZeros(raw) : raw;
  if (!digits) return '';
  const numerals = new Intl.NumberFormat(options.locale, { numberingSystem, useGrouping: false });
  return `.${[...digits].map(digit => numerals.format(Number(digit))).join('')}`;
}

// A linear scan: the regular expression /0+$/ backtracks quadratically on a long run of zeros that is not trailing.
function withoutTrailingZeros(digits: string): string {
  let end = digits.length;
  while (end > 0 && digits[end - 1] === '0') {
    end--;
  }
  return digits.slice(0, end);
}

/**
 * `<time>` presentation of one instant: the machine-readable `datetime` keeps the exact source value while the
 * text is formatted by {@link formatZonedInstant}. `fallback` is shown when the value is missing or unparseable.
 */
@Component({
  selector: 'ib-zoned-instant',
  template: `@if (text(); as shown) {<time [attr.datetime]="value()">{{ shown }}</time>} @else {<span>{{ fallback() }}</span>}`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ZonedInstantComponent {
  readonly value = input<string | null | undefined>(null);
  readonly locale = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly zoneLabel = input.required<string>();
  readonly precision = input<ZonedInstantPrecision>('minute');
  readonly trimFraction = input(false);
  readonly fallback = input('');
  protected readonly text = computed(() => formatZonedInstant(this.value(), {
    locale: this.locale(), timeZone: this.timeZone(), zoneLabel: this.zoneLabel(),
    precision: this.precision(), trimFraction: this.trimFraction(),
  }));
}
