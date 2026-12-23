import { describe, expect, it } from 'vitest';
import {
  formatAxisValue,
  formatBytes,
  formatCategory,
  formatCount,
  formatMonth,
  formatShortDate,
  formatValue,
  toNumber,
} from './format';

describe('report values', () => {
  it('formats each column type the way hospital staff read it', () => {
    expect(formatValue(1234567, 'Integer')).toBe('12,34,567');
    expect(formatValue(12.345, 'Decimal')).toBe('12.35');
    expect(formatValue(123456.5, 'Money')).toMatch(/1,23,456\.50/);
    expect(formatValue(45.25, 'Percent')).toBe('45.3%');
    expect(formatValue(3.25, 'Days')).toBe('3.3');
    expect(formatValue(3.25, 'Days', 'figure')).toBe('3.3 days');
    expect(formatValue(42, 'Minutes')).toBe('42 min');
    expect(formatValue('Cardiology', 'Text')).toBe('Cardiology');
    expect(formatValue(true, 'Text')).toBe('Yes');
  });

  it('shows blanks as a dash and never throws on odd input', () => {
    expect(formatValue(null, 'Money')).toBe('—');
    expect(formatValue(undefined, 'Integer')).toBe('—');
    expect(formatValue('', 'Text')).toBe('—');
    expect(formatValue('n/a', 'Integer')).toBe('n/a');
  });

  it("shows a totals row's label as written, whatever its column's type", () => {
    // The stock transaction report's first column is a date and time, and its totals row says "Total" there: the
    // whole page failed to draw (RangeError: Invalid time value).
    expect(formatValue('Total', 'DateTime')).toBe('Total');
    expect(formatValue('Total', 'Date')).toBe('Total');
    expect(formatValue('Total for the period', 'Date')).toBe('Total for the period');
    expect(formatValue('2026-09-01T00:00:00', 'Date')).toMatch(/^01 Sept? 2026$/);
    expect(formatValue('Total', 'Month')).toBe('Total');
    expect(formatValue('Total', 'Integer')).toBe('Total');
    expect(formatCategory('Total', 'DateTime')).toBe('Total');
    expect(formatValue('2026-12-09T05:40:00Z', 'DateTime')).toMatch(/^09 Dec 2026, 11:10\s?am$/i);
  });

  it('reads calendar dates and months without shifting the day', () => {
    expect(formatValue('2026-09-01', 'Date')).toMatch(/^01 Sept? 2026$/);
    expect(formatMonth('2026-09-01')).toMatch(/^Sept? 2026$/);
    expect(formatShortDate('2026-01-31')).toMatch(/^31 Jan$/);
    expect(formatCategory('2026-03-05', 'Date')).toMatch(/^5 Mar$/);
    expect(formatCategory('Cardiology', 'Text')).toBe('Cardiology');
    expect(formatMonth('not a date')).toBe('not a date');
  });

  it('converts numeric cells only', () => {
    expect(toNumber(12)).toBe(12);
    expect(toNumber('12.5')).toBe(12.5);
    expect(toNumber('Cardiology')).toBeNull();
    expect(toNumber(null)).toBeNull();
    expect(toNumber(Number.NaN)).toBeNull();
  });
});

describe('charts', () => {
  it('keeps axis labels short', () => {
    expect(formatAxisValue(2_500_000, 'Money')).toBe('₹25 L');
    expect(formatAxisValue(45, 'Percent')).toBe('45%');
    expect(formatAxisValue(30, 'Minutes')).toBe('30 min');
    expect(formatAxisValue(1200, 'Integer')).toBe('1,200');
  });
});

describe('small helpers', () => {
  it('formats sizes and counts', () => {
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(2048)).toBe('2 KB');
    expect(formatBytes(1_572_864)).toBe('1.5 MB');
    expect(formatCount(1, 'row')).toBe('1 row');
    expect(formatCount(1200, 'row')).toBe('1,200 rows');
  });
});
