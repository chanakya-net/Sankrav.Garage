/**
 * Money and quantity helpers for the PWA, matching the API exactly. Amounts are whole paise; quantities are decimal
 * text with at most three places. All arithmetic runs on BigInt in thousandths, so no binary floating point is ever
 * used. Each line total is rounded once, half away from zero, then lines are added up. The shared cases in
 * tests/contracts/money-v1.json are checked by both the .NET tests and this file's spec.
 */
const QUANTITY_PATTERN = /^-?\d{1,5}(\.\d{1,3})?$/;
const MAX_QUANTITY_THOUSANDTHS = 99_999_999n;
const THOUSAND = 1000n;
const RUPEE = '₹';

/** Quantity as BigInt thousandths: "3.5" is 3500n. Null when the text is not a valid quantity. */
export function parseQuantity(text: string | null | undefined): bigint | null {
  const trimmed = (text ?? '').trim();
  if (!QUANTITY_PATTERN.test(trimmed)) {
    return null;
  }

  const negative = trimmed.startsWith('-');
  const [whole, fraction = ''] = (negative ? trimmed.slice(1) : trimmed).split('.');
  const value = BigInt(whole) * THOUSAND + BigInt(fraction.padEnd(3, '0'));
  return negative ? -value : value;
}

/** A planned or used quantity: above zero and below the cap. */
export function isValidQuantity(text: string | null | undefined): boolean {
  const value = parseQuantity(text);
  return value !== null && value > 0n && value <= MAX_QUANTITY_THOUSANDTHS;
}

/** A correction may be negative but never zero. */
export function isValidCorrection(text: string | null | undefined): boolean {
  const value = parseQuantity(text);
  return value !== null && value !== 0n && (value < 0n ? -value : value) <= MAX_QUANTITY_THOUSANDTHS;
}

/** Shortest exact text: 3500n is "3.5", 4000n is "4". */
export function formatQuantity(thousandths: bigint): string {
  const negative = thousandths < 0n;
  const abs = negative ? -thousandths : thousandths;
  const whole = abs / THOUSAND;
  const fraction = (abs % THOUSAND).toString().padStart(3, '0').replace(/0+$/, '');
  return `${negative ? '-' : ''}${whole}${fraction ? '.' + fraction : ''}`;
}

/** Quantity times unit price, rounded once half away from zero, in paise. */
export function lineTotalPaise(quantityThousandths: bigint, unitPricePaise: bigint): bigint {
  const product = quantityThousandths * unitPricePaise;
  const negative = product < 0n;
  const abs = negative ? -product : product;
  const rounded = (abs + THOUSAND / 2n) / THOUSAND;
  return negative ? -rounded : rounded;
}

/** Rupees typed by staff ("600", "350.5") as paise; null when not a valid amount. */
export function parseRupees(text: string | null | undefined): bigint | null {
  const trimmed = (text ?? '').trim().replaceAll(',', '');
  if (!/^\d{1,8}(\.\d{1,2})?$/.test(trimmed)) {
    return null;
  }

  const [whole, fraction = ''] = trimmed.split('.');
  return BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'));
}

/** Paise as rupees text for an input box: 60000 is "600", 35050 is "350.50". */
export function rupeesInput(paise: number | bigint | null | undefined): string {
  if (paise === null || paise === undefined) {
    return '';
  }

  const value = BigInt(paise);
  const fraction = value % 100n;
  return fraction === 0n ? (value / 100n).toString() : `${value / 100n}.${fraction.toString().padStart(2, '0')}`;
}

/** Rupee text with Indian grouping, as on estimates and emails: 12345678 paise is "₹1,23,456.78". */
export function formatRupees(paise: number | bigint | null | undefined): string {
  if (paise === null || paise === undefined) {
    return '';
  }

  const value = BigInt(paise);
  const negative = value < 0n;
  const abs = negative ? -value : value;
  const digits = (abs / 100n).toString();
  const fraction = abs % 100n;
  const grouped = digits.length <= 3 ? digits : groupIndian(digits);
  const text = fraction === 0n ? grouped : `${grouped}.${fraction.toString().padStart(2, '0')}`;
  return `${negative ? '-' : ''}${RUPEE}${text}`;
}

function groupIndian(digits: string): string {
  const last3 = digits.slice(-3);
  let rest = digits.slice(0, -3);
  const parts: string[] = [];
  while (rest.length > 2) {
    parts.unshift(rest.slice(-2));
    rest = rest.slice(0, -2);
  }

  if (rest.length > 0) {
    parts.unshift(rest);
  }

  return `${parts.join(',')},${last3}`;
}
