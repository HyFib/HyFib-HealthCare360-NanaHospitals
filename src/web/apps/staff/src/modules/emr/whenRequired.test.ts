import { describe, expect, it } from 'vitest';
import { isWhenRequired as wardWhenRequired } from '../inpatient/nursingApi';
import {
  directionsText,
  dosesPerDay,
  hasDoseLimits,
  hoursText,
  isAsDirected,
  isWhenRequired,
  mentionsWhenRequired,
  mostDosesIn24Hours,
} from './dosing';
import {
  autoQuantity,
  emptyLine,
  fromSavedItem,
  inpatientRxFormSchema,
  rxFormSchema,
  toItemRequest,
  whenRequiredPerDay,
  type RxFormValues,
  type RxLineValues,
} from './prescriptionForm';

// A medicine given only when required (SOS) says how soon the next dose may go, and may say the most doses in 24 hours
// (review MAR-1): an in-patient prescription needs the first, as the server asks before signing, and the quantity is
// counted at the most the medicine may be given.

function line(partial: Partial<RxLineValues>): RxLineValues {
  return {
    ...emptyLine(),
    drugName: 'Dolo 650',
    genericName: 'Paracetamol',
    strength: '650 mg',
    dosageForm: 'Tablet',
    route: 'Oral',
    dose: '1 tab',
    frequency: 'SOS',
    durationDays: 3,
    ...partial,
  };
}

const form = (lines: RxLineValues[]): RxFormValues => ({ lines, advice: '', notes: '', refillsAllowed: 0 });

describe('a medicine given when required', () => {
  it('is SOS, or a custom PRN, "as needed" or "as required"; not "as directed" or a schedule', () => {
    expect(isWhenRequired('SOS')).toBe(true);
    expect(isWhenRequired('Custom', 'PRN')).toBe(true);
    expect(isWhenRequired('Custom', 'as needed')).toBe(true);
    expect(isWhenRequired('Custom', 'As directed')).toBe(false);
    expect(isWhenRequired('Custom', '1-0-1')).toBe(false);
    expect(isWhenRequired('TDS')).toBe(false);
    // The ward's order form reads its free-text frequency the same way.
    expect(['SOS', 'prn', 'As needed', 'as required'].every(wardWhenRequired)).toBe(true);
    expect(['As directed', 'STAT', 'Q6H'].some(wardWhenRequired)).toBe(false);
  });

  it('is counted at the most it may be given in 24 hours', () => {
    expect(mostDosesIn24Hours(4)).toBe(6);
    expect(mostDosesIn24Hours(5)).toBe(5);
    expect(mostDosesIn24Hours(7)).toBe(4);
    expect(mostDosesIn24Hours(0.5)).toBe(48);
    expect(dosesPerDay('SOS', null, null, 6)).toBe(4);
    expect(dosesPerDay('SOS', null, 3, 6)).toBe(3);
    expect(dosesPerDay('SOS', null, 6, 6)).toBe(4);
    expect(dosesPerDay('SOS')).toBeNull();
    expect(dosesPerDay('BD', null, null, 6)).toBe(2);
  });

  it('gets a quantity from its least time between doses', () => {
    expect(autoQuantity(line({}))).toBeNull();
    expect(autoQuantity(line({ minIntervalHours: 6 }))).toBe(12);
    expect(autoQuantity(line({ minIntervalHours: 6, maxPer24Hours: 3 }))).toBe(9);
    expect(whenRequiredPerDay(line({ frequency: 'TDS', minIntervalHours: 6 }))).toBeNull();
  });

  it('sends its limits, and none for another medicine', () => {
    expect(toItemRequest(line({ minIntervalHours: 6, maxPer24Hours: 3 }))).toMatchObject({
      minIntervalHours: 6,
      dosesPerDay: 3,
    });
    expect(toItemRequest(line({ frequency: 'TDS', minIntervalHours: 6, maxPer24Hours: 3 }))).toMatchObject({
      minIntervalHours: null,
      dosesPerDay: null,
    });
  });

  it('reads its limits back, a most that the hours allow anyway left blank', () => {
    const saved = {
      drugItemId: null,
      drugName: 'Dolo 650',
      genericName: 'Paracetamol',
      strength: '650 mg',
      dosageForm: 'Tablet',
      route: 'Oral',
      dose: '1 tab',
      frequency: 'SOS' as const,
      customFrequency: null,
      durationDays: 3,
      quantity: 12,
      instructions: null,
      isControlledDrug: false,
      controlledSchedule: null,
    };
    expect(fromSavedItem({ ...saved, dosesPerDay: 4, minIntervalHours: 6 })).toMatchObject({
      minIntervalHours: 6,
      maxPer24Hours: null,
      quantity: null,
    });
    expect(fromSavedItem({ ...saved, dosesPerDay: 3, minIntervalHours: 6, quantity: 9 })).toMatchObject({
      minIntervalHours: 6,
      maxPer24Hours: 3,
      quantity: null,
    });
  });

  it('needs the least time between doses on an in-patient prescription only', () => {
    // With no limits its quantity is not counted: the doctor types it.
    const unlimited = form([line({ quantity: 10 })]);
    expect(rxFormSchema.safeParse(unlimited).success).toBe(true);
    const inpatient = inpatientRxFormSchema.safeParse(unlimited);
    expect(inpatient.success).toBe(false);
    expect(inpatient.error?.issues[0]?.path).toEqual(['lines', 0, 'minIntervalHours']);
    expect(inpatientRxFormSchema.safeParse(form([line({ minIntervalHours: 6 })])).success).toBe(true);
    expect(inpatientRxFormSchema.safeParse(form([line({ frequency: 'TDS', quantity: 9 })])).success).toBe(true);
  });

  it('is chosen as SOS: free text that only mentions it is refused', () => {
    expect(['SOS 6 hourly', 'Q6H PRN', 'PRN for pain', 'when required', 's.o.s.'].every(mentionsWhenRequired)).toBe(
      true,
    );
    expect(['1-0-1', '8 hourly', 'As directed', 'for 5 doses'].some(mentionsWhenRequired)).toBe(false);
    expect(
      [
        'as reqd',
        'As req.',
        'whenever needed',
        'if necessary',
        'As necessary',
        'need-based',
        'On demand',
        'आवश्यकता होने पर',
        'जरूरत पड़ने पर',
        'ज़रूरत हो तो',
        'தேவைப்படும்போது மட்டும்',
        'தேவைப்பட்டால்',
      ].every(mentionsWhenRequired),
    ).toBe(true);
    expect(
      ['Alternate days', 'as requested by surgeon', 'दिन में दो बार', 'நாளொன்றுக்கு இரண்டு முறை'].some(mentionsWhenRequired),
    ).toBe(false);
    const mixed = rxFormSchema.safeParse(
      form([line({ frequency: 'Custom', customFrequency: 'SOS 6 hourly', quantity: 10 })]),
    );
    expect(mixed.success).toBe(false);
    expect(mixed.error?.issues.map((i) => i.path)).toContainEqual(['lines', 0, 'customFrequency']);
  });

  it('says its limits in the directions', () => {
    expect(hoursText(6)).toBe('6 hours');
    expect(hoursText(1)).toBe('1 hour');
    expect(hoursText(0.5)).toBe('30 minutes');
    expect(hoursText(1.5)).toBe('1 hour 30 minutes');
    expect(
      directionsText({ dose: '1 tab', frequency: 'SOS', durationDays: 3, minIntervalHours: 6, maxPer24Hours: 3 }),
    ).toBe('1 tab · only when required (SOS) · at least 6 hours apart · at most 3 in 24 hours · 3 days');
  });
});

// An in-patient prescription "as directed" has no schedule of its own: it carries its limits as one given when required does,
// and the ward keeps to them (SRS revision 2.7).
describe('a medicine as directed', () => {
  const directed = (partial: Partial<RxLineValues> = {}) =>
    line({ frequency: 'Custom', customFrequency: 'As directed', quantity: 10, ...partial });

  it('is a custom frequency of those words, whatever the spaces, case and punctuation', () => {
    expect(['As directed', 'as-directed', 'AS DIRECTED', 'as.directed'].every((t) => isAsDirected('Custom', t))).toBe(
      true,
    );
    expect(isAsDirected('SOS', 'As directed')).toBe(false);
    expect(isAsDirected('Custom', 'PRN')).toBe(false);
    expect(isAsDirected('Custom', null)).toBe(false);
    expect(hasDoseLimits('Custom', 'As directed')).toBe(true);
    expect(hasDoseLimits('SOS')).toBe(true);
    expect(hasDoseLimits('TDS')).toBe(false);
  });

  it('is signed in-patient only with a limit, the least hours or the most doses', () => {
    const unlimited = inpatientRxFormSchema.safeParse(form([directed()]));
    expect(unlimited.success).toBe(false);
    expect(unlimited.error?.issues[0]?.path).toEqual(['lines', 0, 'minIntervalHours']);
    expect(inpatientRxFormSchema.safeParse(form([directed({ minIntervalHours: 6 })])).success).toBe(true);
    expect(inpatientRxFormSchema.safeParse(form([directed({ maxPer24Hours: 3 })])).success).toBe(true);
    // An out-patient prescription is unchanged.
    expect(rxFormSchema.safeParse(form([directed()])).success).toBe(true);
  });

  it('is counted, sent and said at its limits', () => {
    expect(whenRequiredPerDay(directed({ minIntervalHours: 6 }))).toBe(4);
    expect(whenRequiredPerDay(directed({ minIntervalHours: 6, maxPer24Hours: 3 }))).toBe(3);
    const request = toItemRequest(directed({ minIntervalHours: 6, maxPer24Hours: 3 }));
    expect([request.minIntervalHours, request.dosesPerDay]).toEqual([6, 3]);
    expect(
      directionsText({
        dose: '1 tab',
        frequency: 'Custom',
        customFrequency: 'As directed',
        durationDays: 3,
        minIntervalHours: 6,
        maxPer24Hours: 3,
      }),
    ).toBe('1 tab · As directed · at least 6 hours apart · at most 3 in 24 hours · 3 days');
    const saved = fromSavedItem({ ...request, quantity: 12 } as Parameters<typeof fromSavedItem>[0]);
    expect([saved.minIntervalHours, saved.maxPer24Hours]).toEqual([6, 3]);
  });
});
