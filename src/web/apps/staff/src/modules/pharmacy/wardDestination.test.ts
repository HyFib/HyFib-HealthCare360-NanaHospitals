import { describe, expect, it } from 'vitest';
import { locationText, wardDestination } from './stayLocation';

// Where an indent's medicines go (review finding PH-4): to the bed the stay has at issue time, not the one the ward gave
// when it raised the indent; the indent's own ward and bed stand in only when the stay cannot be read.

describe('where the medicines of an indent go', () => {
  const raisedFrom = { wardName: 'General Ward — Male', bedLabel: 'GW-07' };

  it('goes to the bed the stay has at issue time, and says the patient moved', () => {
    const now = { wardName: 'ICU', bedLabel: 'ICU-02' };
    expect(wardDestination(raisedFrom, now)).toEqual({ location: now, fromStay: true, moved: true });
    expect(locationText(now)).toBe('ICU / ICU-02');
  });

  it('is not a move when the stay is where the indent says, whatever the case or spaces', () => {
    expect(wardDestination(raisedFrom, { wardName: 'general ward — male ', bedLabel: 'gw-07' }).moved).toBe(false);
    expect(wardDestination({ wardName: null, bedLabel: null }, { wardName: 'ICU', bedLabel: 'ICU-02' }).moved).toBe(
      false,
    );
  });

  it('falls back to the indent when the stay cannot be read', () => {
    expect(wardDestination(raisedFrom, null)).toEqual({ location: raisedFrom, fromStay: false, moved: false });
    expect(wardDestination(raisedFrom, { wardName: null, bedLabel: null }).fromStay).toBe(false);
    expect(locationText({ wardName: null, bedLabel: ' ' })).toBeNull();
  });
});
