import fs from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  formatQuantity,
  formatRupees,
  isValidCorrection,
  isValidQuantity,
  lineTotalPaise,
  parseQuantity,
  parseRupees,
  rupeesInput,
} from './money';

interface MoneyContract {
  readonly parseQuantity: readonly { text: string; valid: boolean; normalized?: string }[];
  readonly lineTotals: readonly { quantity: string; unitPricePaise: number; totalPaise: number }[];
  readonly workedExample: Record<string, unknown>;
  readonly formatRupees: readonly { paise: number; text: string }[];
}

/** Parses a quantity the contract says is valid. */
function quantity(text: string): bigint {
  const value = parseQuantity(text);
  if (value === null) {
    throw new Error(`Contract quantity "${text}" did not parse`);
  }
  return value;
}

/** The same file the .NET Domain and API tests read, so the phone and the server can never disagree. */
const contract = JSON.parse(
  fs.readFileSync(path.resolve(process.cwd(), '../../../tests/contracts/money-v1.json'), 'utf8'),
) as MoneyContract;

describe('money helpers match tests/contracts/money-v1.json', () => {
  it('parses quantities strictly and normalizes them', () => {
    for (const testCase of contract.parseQuantity) {
      const valid = isValidQuantity(testCase.text) || isValidCorrection(testCase.text);
      expect(valid, testCase.text).toBe(testCase.valid);
      if (testCase.valid) {
        expect(formatQuantity(quantity(testCase.text))).toBe(testCase.normalized);
      }
    }
  });

  it('rounds each line total once, half away from zero', () => {
    for (const testCase of contract.lineTotals) {
      const total = lineTotalPaise(quantity(testCase.quantity), BigInt(testCase.unitPricePaise));
      expect(total, testCase.quantity).toBe(BigInt(testCase.totalPaise));
    }
  });

  it('adds up the worked example the same way as the design', () => {
    const example = contract.workedExample;
    for (const key of ['estimateV1', 'estimateV2', 'completion']) {
      const lines = example[key] as { quantity: string; unitPricePaise: number }[];
      const total = lines.reduce((sum, l) => sum + lineTotalPaise(quantity(l.quantity), BigInt(l.unitPricePaise)), 0n);
      expect(total).toBe(BigInt(example[`${key}TotalPaise`] as number));
    }
  });

  it('formats rupees with Indian grouping', () => {
    for (const testCase of contract.formatRupees) {
      expect(formatRupees(testCase.paise)).toBe(testCase.text);
    }
  });

  it('reads typed rupees into paise and back', () => {
    expect(parseRupees('600')).toBe(60_000n);
    expect(parseRupees('350.5')).toBe(35_050n);
    expect(parseRupees('1,200')).toBe(120_000n);
    expect(parseRupees('12.345')).toBeNull();
    expect(parseRupees('-5')).toBeNull();
    expect(rupeesInput(35_050)).toBe('350.50');
    expect(rupeesInput(60_000)).toBe('600');
  });
});
