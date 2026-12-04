import { describe, expect, it } from 'vitest';
import { checkChange, formatChecks, renderNumber, type FormatChange } from './numberFormat';

// The same cases as the server's NumberIssuedNumbersTests: a changed format must not be able to make the numbers the series
// has issued already in the format it has now. The editor says what the server says.

const issuedClash =
  'This series has issued numbers in {FAC}OB{YY}{SEQ:6}, which can make the same numbers: the two differ only in digits, ' +
  'dates or the length of the running number. Change the letters, - or / so that new numbers can be told apart from those ' +
  'already issued.';

function opBill(overrides: Partial<FormatChange> = {}): FormatChange {
  return {
    name: 'OP bill',
    perFacility: true,
    isLocked: false,
    maxLength: 24,
    defaultFormat: '{FAC}OB{YY}{SEQ:6}',
    format: '{FAC}OB{YY}{SEQ:6}',
    resetPolicy: 'Yearly',
    startAt: null,
    currentFormat: '{FAC}OB{YY}{SEQ:6}',
    currentResetPolicy: 'Yearly',
    lastNumber: 0,
    facilityCount: 1,
    longestFacilityCode: 6,
    otherFormats: [],
    ...overrides,
  };
}

describe('a changed format and the numbers issued already', () => {
  it('refuses a format that can make them again', () => {
    // Bill 110001 of a year counted yearly, and the first bill of November counted monthly as {YY}{MM}{SEQ:4}.
    expect(renderNumber('{FAC}OB{YY}{SEQ:6}', 110_001, 'NH', { year: 2026, month: 3, day: 1 })).toBe(
      renderNumber('{FAC}OB{YY}{MM}{SEQ:4}', 1, 'NH', { year: 2026, month: 11, day: 1 }),
    );

    const monthly = opBill({ format: '{FAC}OB{YY}{MM}{SEQ:4}', resetPolicy: 'Monthly', lastNumber: 120_000 });
    expect(checkChange(monthly)).toEqual({ format: [issuedClash] });
    expect(formatChecks(monthly)).toContainEqual({ ok: false, text: issuedClash });

    const apart = opBill({ format: '{FAC}OB{YY}{MM}-{SEQ:4}', resetPolicy: 'Monthly' });
    expect(checkChange(apart)).toEqual({});
    expect(formatChecks(apart)).toContainEqual({
      ok: true,
      text: 'Cannot make a number this series has already issued.',
    });
  });

  it('refuses restoring the default when it can make the numbers of the format in use', () => {
    expect(
      checkChange(opBill({ currentFormat: '{FAC}OB{YY}{MM}{SEQ:4}', currentResetPolicy: 'Monthly' })).format,
    ).toHaveLength(1);
  });

  it.each(['{FAC}OB{YY}{SEQ:7}', '{FAC}OB{YY}{SEQ:5}', '{FAC}OB{YY}{SEQ}'])(
    'lets only the padding of the running number change: %s',
    (format) => {
      expect(checkChange(opBill({ format }))).toEqual({});
    },
  );

  it('checks a padding change in full when the format in use lacks the date of its period', () => {
    const legacy = opBill({ format: '{FAC}OB{SEQ:7}', currentFormat: '{FAC}OB{SEQ:6}', resetPolicy: 'Never' });
    expect(checkChange(legacy).format).toHaveLength(1);
  });

  it('compares a format stored without {FAC}, for a series that must carry it, as its numbers were made', () => {
    const uhid = opBill({
      name: 'UHID',
      perFacility: false,
      facilityCodeReason: 'UHIDs of two facilities must never be the same.',
      maxLength: 20,
      defaultFormat: '{FAC}{YY}{SEQ:6}',
      format: '{FAC}{YY}{SEQ:7}',
      resetPolicy: 'Never',
      currentFormat: '{YY}{SEQ:6}',
      currentResetPolicy: 'Never',
      facilityCode: 'NH',
    });
    expect(checkChange(uhid)).toEqual({});
    expect(checkChange({ ...uhid, format: '{FAC}{SEQ:8}' }).format?.[0]).toMatch(
      /^This series has issued numbers in \{FAC\}\{YY\}\{SEQ:6\}/,
    );
  });

  it('says nothing of the numbers issued while the format stays as it is', () => {
    expect(formatChecks(opBill()).map((check) => check.text)).not.toContain(
      'Cannot make a number this series has already issued.',
    );
  });
});
