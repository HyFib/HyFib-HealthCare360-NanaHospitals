import { describe, expect, it } from 'vitest';
import { parsePlace } from './place';

describe('parsePlace', () => {
  it('reads the part of the dashboard, and the report open in it', () => {
    expect(parsePlace('#figures')).toEqual({ view: 'figures' });
    expect(parsePlace('#monthly')).toEqual({ view: 'monthly' });
    expect(parsePlace('#reports')).toEqual({ view: 'reports' });
    expect(parsePlace('#reports/op-census')).toEqual({ view: 'reports', reportId: 'op-census' });
  });

  it('takes nothing else from the address', () => {
    expect(parsePlace('')).toBeNull();
    expect(parsePlace('#admin')).toBeNull();
    expect(parsePlace('#reports/..%2Fkpis')).toEqual({ view: 'reports' });
  });
});
