import { formatKpi, type KpiUnit } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import { axisTicks } from './trend';

const labels = (lowest: number, highest: number, unit: KpiUnit) =>
  axisTicks(lowest, highest, unit).map((tick) => formatKpi(tick, unit));

describe('axisTicks', () => {
  it('goes in round steps from zero to one at or above the highest figure', () => {
    expect(axisTicks(1_900, 2_480, 'count')).toEqual([0, 1_000, 2_000, 3_000]);
    expect(labels(61.2, 83.4, 'percent')).toEqual(['0.0%', '50.0%', '100.0%']);
    expect(labels(0, 12_35_000, 'inr')).toEqual(['₹0', '₹5 L', '₹10 L', '₹15 L']);
    expect(labels(2.1, 4.8, 'days')).toEqual(['0.0 days', '2.0 days', '4.0 days', '6.0 days']);
  });

  it('has a line at every figure it names', () => {
    // Half way to 5 there is no visit to name: the line was labelled 3 and drawn at 2.5.
    expect(axisTicks(0, 5, 'count')).toEqual([0, 2, 4, 6]);
    expect(axisTicks(0, 1, 'count')).toEqual([0, 1]);
    for (const highest of [0, 0.04, 0.7, 1, 3, 7, 9.9, 42, 100, 999, 12_345]) {
      for (const unit of ['count', 'percent', 'days', 'inr', 'score'] as const) {
        const shown = labels(0, highest, unit);
        expect(new Set(shown).size, `${highest} ${unit}: ${shown.join(', ')}`).toBe(shown.length);
        expect(Math.max(...axisTicks(0, highest, unit))).toBeGreaterThanOrEqual(highest);
      }
    }
  });

  it('goes below zero for a score that does', () => {
    expect(labels(-35, 62, 'score')).toEqual(['−50', '0', '+50', '+100']);
    expect(labels(-40, -10, 'score')).toEqual(['−40', '−20', '0']);
  });

  it('has a line at zero and one above when every figure is zero', () => {
    expect(labels(0, 0, 'count')).toEqual(['0', '1']);
    expect(labels(0, 0, 'inr')).toEqual(['₹0', '₹1']);
  });
});
