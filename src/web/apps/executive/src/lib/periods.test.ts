import { describe, expect, it } from 'vitest';
import { DEFAULT_PERIOD, isPeriodKey, periodLabel, periodRange, PERIODS, recentMonths } from './periods';

describe('periodRange', () => {
  it('gives the dates of each period as of a day', () => {
    const today = '2026-12-22';
    expect(periodRange('today', today)).toEqual({ from: '2026-12-22', to: '2026-12-22' });
    expect(periodRange('yesterday', today)).toEqual({ from: '2026-12-21', to: '2026-12-21' });
    expect(periodRange('last7Days', today)).toEqual({ from: '2026-12-16', to: '2026-12-22' });
    expect(periodRange('thisMonth', today)).toEqual({ from: '2026-12-01', to: '2026-12-22' });
    expect(periodRange('lastMonth', today)).toEqual({ from: '2026-11-01', to: '2026-11-30' });
    expect(periodRange('thisQuarter', today)).toEqual({ from: '2026-10-01', to: '2026-12-22' });
    expect(periodRange('thisFinancialYear', today)).toEqual({ from: '2026-04-01', to: '2026-12-22' });
  });

  it('crosses the year and the financial year as the calendar does', () => {
    expect(periodRange('yesterday', '2027-01-01')).toEqual({ from: '2026-12-31', to: '2026-12-31' });
    expect(periodRange('lastMonth', '2027-01-15')).toEqual({ from: '2026-12-01', to: '2026-12-31' });
    expect(periodRange('thisQuarter', '2027-02-10')).toEqual({ from: '2027-01-01', to: '2027-02-10' });
    // January to March belong to the financial year that began the April before.
    expect(periodRange('thisFinancialYear', '2027-03-31')).toEqual({ from: '2026-04-01', to: '2027-03-31' });
    expect(periodRange('thisFinancialYear', '2027-04-01')).toEqual({ from: '2027-04-01', to: '2027-04-01' });
  });

  it('knows a leap year', () => {
    expect(periodRange('lastMonth', '2028-03-05')).toEqual({ from: '2028-02-01', to: '2028-02-29' });
    expect(periodRange('last7Days', '2028-03-02')).toEqual({ from: '2028-02-25', to: '2028-03-02' });
  });
});

describe('period keys', () => {
  it('accepts only the periods offered', () => {
    expect(PERIODS.map((p) => p.value)).toContain(DEFAULT_PERIOD);
    expect(isPeriodKey('lastMonth')).toBe(true);
    expect(isPeriodKey('custom')).toBe(false);
    expect(isPeriodKey(undefined)).toBe(false);
    expect(periodLabel('thisFinancialYear')).toBe('This financial year');
  });
});

describe('recentMonths', () => {
  it('lists the running month first, and goes back over the year', () => {
    const months = recentMonths('2026-02-28', 4);
    expect(months.map((m) => m.value)).toEqual(['2026-02-01', '2026-01-01', '2025-12-01', '2025-11-01']);
    expect(months.map((m) => m.label)).toEqual([
      'February 2026 (so far)',
      'January 2026',
      'December 2025',
      'November 2025',
    ]);
  });
});
