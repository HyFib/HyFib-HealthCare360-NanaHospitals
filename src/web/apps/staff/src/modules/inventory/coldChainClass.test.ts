import { describe, expect, it } from 'vitest';
import { weakensClass } from './labels';

// Taking an item off the cold chain waits for a pharmacist (SC-8), as a drug handled less strictly does: the item form
// asks for the reason and says the change waits, as the server will.

const INSULIN = {
  schedule: 'H' as const,
  isControlled: false,
  isHighAlert: true,
  telemedicineList: null,
  isColdChain: true,
};

describe('an item taken off the cold chain (DrugSafetyClass.IsWeakenedBy)', () => {
  it('is handled less strictly', () => {
    expect(weakensClass(INSULIN, { ...INSULIN, isColdChain: false })).toBe(true);
  });

  it('put on the cold chain, or left on it, is not', () => {
    expect(weakensClass({ ...INSULIN, isColdChain: false }, INSULIN)).toBe(false);
    expect(weakensClass(INSULIN, INSULIN)).toBe(false);
  });

  it('is judged only when the form says where it is now', () => {
    const withoutColdChain = {
      schedule: INSULIN.schedule,
      isControlled: false,
      isHighAlert: true,
      telemedicineList: null,
    };
    expect(weakensClass(INSULIN, withoutColdChain)).toBe(false);
  });
});
