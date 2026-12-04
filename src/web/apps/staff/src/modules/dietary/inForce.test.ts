import { describe, expect, it } from 'vitest';
import { dietInForce } from './rules';

// A diet changed from a later day (SC-1): the order in force stays active until the day before the change, which waits
// for its first day. The admission's panel shows the diet served today, and the change to come beside it.

const TODAY = '2026-12-02';

const order = (id: string, startDate: string, endDate: string | null = null, status = 'Active') => ({
  id,
  status,
  startDate,
  endDate,
});

describe('dietInForce', () => {
  it('shows the diet served today, with a change from tomorrow beside it', () => {
    // Newest first, as the server lists them.
    const change = order('npo', '2026-12-03');
    const normal = order('normal', '2026-11-28', '2026-12-02');

    expect(dietInForce([change, normal], TODAY)).toEqual({ current: normal, next: change });
  });

  it('shows the change once its day has come, though the order it replaced is not closed yet', () => {
    const change = order('npo', '2026-12-02');
    const ended = order('normal', '2026-11-28', '2026-12-01');

    expect(dietInForce([change, ended], TODAY)).toEqual({ current: change, next: null });
  });

  it('shows an order waiting for its first day when nothing is served today', () => {
    const waiting = order('soft', '2026-12-03');
    const stopped = order('normal', '2026-11-28', '2026-12-02', 'Stopped');

    expect(dietInForce([waiting, stopped], TODAY)).toEqual({ current: waiting, next: null });
  });

  it('shows nothing when no order is active', () => {
    expect(dietInForce([order('normal', '2026-11-28', '2026-12-01', 'Completed')], TODAY)).toEqual({
      current: null,
      next: null,
    });
  });
});
