export interface YearMonth {
  readonly year: number;
  readonly month: number;
  readonly ordinal: number;
}

export const MONTHS_PER_YEAR = 12;
export const QUARTERS_PER_YEAR = 4;
export const MONTHS_PER_QUARTER = 3;

const YEAR_MONTH_PATTERN = /^(\d{4})-(\d{2})$/;

export function parseYearMonth(value: string | null | undefined): YearMonth | null {
  if (!value) {
    return null;
  }
  const match = YEAR_MONTH_PATTERN.exec(value.trim());
  if (!match) {
    return null;
  }
  const year = Number(match[1]);
  const month = Number(match[2]);
  if (month < 1 || month > MONTHS_PER_YEAR) {
    return null;
  }
  return {
    year,
    month,
    ordinal: year * MONTHS_PER_YEAR + (month - 1),
  };
}

export function formatYearMonth(year: number, month: number): string {
  return `${String(year).padStart(4, '0')}-${String(month).padStart(2, '0')}`;
}

export function ordinalToYearMonth(ordinal: number): YearMonth {
  const year = Math.floor(ordinal / MONTHS_PER_YEAR);
  const month = (((ordinal % MONTHS_PER_YEAR) + MONTHS_PER_YEAR) % MONTHS_PER_YEAR) + 1;
  return { year, month, ordinal };
}

export function normalizeFiscalStartMonth(month: number): number {
  return Number.isInteger(month) && month >= 1 && month <= MONTHS_PER_YEAR ? month : 4;
}

export function alignToQuarterStart(parsed: YearMonth, startMonth: number): string {
  const offset = (((parsed.month - startMonth) % MONTHS_PER_YEAR) + MONTHS_PER_YEAR) % MONTHS_PER_YEAR;
  const quarterOffset = Math.floor(offset / MONTHS_PER_QUARTER) * MONTHS_PER_QUARTER;
  const start = ordinalToYearMonth(parsed.ordinal - (offset - quarterOffset));
  return formatYearMonth(start.year, start.month);
}
