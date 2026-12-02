import { describe, expect, it } from 'vitest';
import { gainsDaysFrom, isScheduledChange, scheduledAround, stopDescription } from './rules';

// A diet change scheduled for a later day is never lost to a nearer order (review of SC-1): an order before it ends the
// day before it, and one from its very day is refused. The screens say so before the order is written, withdraw a
// waiting change instead of stopping it, and tell whoever stops a diet that today's remaining meals go too.

const TODAY = '2026-12-02';

const order = (id: string, startDate: string, endDate: string | null = null, status = 'Active') => ({
  id,
  status,
  startDate,
  endDate,
});

describe('scheduledAround', () => {
  const normal = order('normal', '2026-11-28', '2026-12-03');
  const nilByMouth = order('npo', '2026-12-04');

  it('a diet from tomorrow ends the day before nil by mouth scheduled for the day of surgery', () => {
    expect(scheduledAround([nilByMouth, normal], '2026-12-03', TODAY)).toEqual({
      clash: null,
      endsBefore: nilByMouth,
      replaces: [],
    });
  });

  it('a diet from the day of surgery meets the change scheduled that day', () => {
    expect(scheduledAround([nilByMouth, normal], '2026-12-04', TODAY)).toEqual({
      clash: nilByMouth,
      endsBefore: null,
      replaces: [],
    });
  });

  it('nothing is in the way of a diet when no change is scheduled after it', () => {
    expect(scheduledAround([normal], TODAY, TODAY)).toEqual({ clash: null, endsBefore: null, replaces: [] });
    expect(scheduledAround([order('soft', '2026-12-03', null, 'Stopped')], TODAY, TODAY)).toEqual({
      clash: null,
      endsBefore: null,
      replaces: [],
    });
  });

  it('nil by mouth replaces the feeding changes scheduled from its day on, and is refused none of them', () => {
    const soft = order('soft', '2026-12-03');
    const liquid = order('liquid', '2026-12-05');

    expect(scheduledAround([liquid, soft, normal], TODAY, TODAY, true)).toEqual({
      clash: null,
      endsBefore: null,
      replaces: [soft, liquid],
    });
    expect(scheduledAround([liquid, soft, normal], '2026-12-03', TODAY, true).replaces).toEqual([soft, liquid]);
    expect(scheduledAround([liquid, soft, normal], '2026-12-04', TODAY, true).replaces).toEqual([liquid]);
  });
});

describe('gainsDaysFrom', () => {
  it('names the order that ends the day before the withdrawn change: the diet in force, or an earlier change', () => {
    const normal = order('normal', '2026-11-28', '2026-12-02');
    const soft = order('soft', '2026-12-03', '2026-12-04');
    const liquid = order('liquid', '2026-12-05');

    expect(gainsDaysFrom([liquid, soft, normal], soft)).toBe(normal);
    expect(gainsDaysFrom([liquid, soft, normal], liquid)).toBe(soft);
    expect(gainsDaysFrom([soft], soft)).toBeNull();
  });
});

describe('isScheduledChange', () => {
  it('is a change waiting for its day, not the diet in force or a withdrawn one', () => {
    expect(isScheduledChange(order('npo', '2026-12-04'), TODAY)).toBe(true);
    expect(isScheduledChange(order('normal', '2026-11-28', '2026-12-03'), TODAY)).toBe(false);
    expect(isScheduledChange(order('npo', TODAY), TODAY)).toBe(false);
    expect(isScheduledChange(order('npo', '2026-12-04', '2026-12-04', 'Stopped'), TODAY)).toBe(false);
  });
});

describe('stopDescription', () => {
  it('warns that today’s meals go too and points nil by mouth from a later day to a change', () => {
    const words = stopDescription(null);

    expect(words).toContain('today’s included, are cancelled');
    expect(words).toContain('For nil by mouth from a later day, use Change diet and choose that day.');
  });

  it('says that a scheduled change still starts', () => {
    expect(stopDescription('Nil by mouth still starts on 04-12-2026.')).toContain(
      'Nil by mouth still starts on 04-12-2026.',
    );
  });
});
