import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  directionsText,
  dosesPerDay,
  durationText,
  frequencyOptionLabel,
  parseCustomFrequency,
  parseDose,
  parseStrengthMg,
  quantityToDispense,
  quantityUnit,
  type DoseAmount,
} from './dosing';

/**
 * The server's readings of doses, strengths and frequencies, which DoseReadingTests writes beside the server's routes
 * (src/test/doseReadings.json): the quantity shown while the doctor types is the one the server will work out only if
 * both read the text alike.
 */
interface ServerReadings {
  doses: Record<string, DoseAmount | null>;
  strengths: Record<string, number[]>;
  frequencies: Record<string, number | null>;
}

const server = JSON.parse(
  readFileSync(join(import.meta.dirname, '..', '..', 'test', 'doseReadings.json'), 'utf8'),
) as ServerReadings;

const MOST = 5000;

/** In thousands, with `separator` between the groups: 1 500 000. */
function grouped(value: number, separator: string): string {
  return String(value).replace(/\B(?=(\d{3})+$)/g, separator);
}

/** In the Indian way: the last three digits, then pairs (15,00,000). */
function inLakhs(value: number): string {
  const digits = String(value);
  if (digits.length <= 3) {
    return digits;
  }
  return `${digits.slice(0, -3).replace(/\B(?=(\d{2})+$)/g, ',')},${digits.slice(-3)}`;
}

/** The ways a whole number of milligrams (or tablets) is written in India, as the server's DoseReadingTests has them. */
const WRITTEN_FORMS: Record<string, (n: number) => [string, DoseAmount]> = {
  mg: (n) => [`${n} mg`, { value: n, unit: 'mg' }],
  'mg with no space': (n) => [`${n}mg`, { value: n, unit: 'mg' }],
  'mg grouped with a comma': (n) => [`${grouped(n, ',')} mg`, { value: n, unit: 'mg' }],
  'mg grouped with a space': (n) => [`${grouped(n, ' ')} mg`, { value: n, unit: 'mg' }],
  'mg grouped with a no-break space': (n) => [`${grouped(n, '\u00a0')} mg`, { value: n, unit: 'mg' }],
  'mg grouped with a narrow no-break space': (n) => [`${grouped(n, '\u202f')} mg`, { value: n, unit: 'mg' }],
  g: (n) => [`${n / 1000} g`, { value: n, unit: 'mg' }],
  gm: (n) => [`${n / 1000} gm`, { value: n, unit: 'mg' }],
  mcg: (n) => [`${n * 1000} mcg`, { value: n, unit: 'mg' }],
  'mcg grouped in thousands': (n) => [`${grouped(n * 1000, ',')} mcg`, { value: n, unit: 'mg' }],
  'mcg grouped in lakhs': (n) => [`${inLakhs(n * 1000)} mcg`, { value: n, unit: 'mg' }],
  'mcg grouped with spaces': (n) => [`${grouped(n * 1000, ' ')} mcg`, { value: n, unit: 'mg' }],
  'µg with the micro sign': (n) => [`${n * 1000} \u00b5g`, { value: n, unit: 'mg' }],
  'μg with the Greek mu': (n) => [`${n * 1000} \u03bcg`, { value: n, unit: 'mg' }],
  tab: (n) => [`${n} tab`, { value: n, unit: 'count' }],
  'tablets grouped with a comma': (n) => [`${grouped(n, ',')} tablets`, { value: n, unit: 'count' }],
};

function sameReading(read: DoseAmount | null, expected: DoseAmount | null): boolean {
  return read === null || expected === null
    ? read === expected
    : read.unit === expected.unit &&
        Math.abs(read.value - expected.value) <= 1e-9 * Math.max(1, Math.abs(expected.value));
}

// A dose is read exactly or not at all (review medication-safety-1): "1,500 mg" was read as one tablet, "1 000 mg" as one
// tablet, "15 mg/kg" as 15 mg and "500 मिलीग्राम" (milligrams in Hindi) as 500 tablets, so the quantity shown was not the
// one the server works out.
describe('reading a dose exactly or not at all, as the server does', () => {
  it.each(Object.keys(WRITTEN_FORMS))('reads every whole number to 5000 written as %s', (form) => {
    const misread: string[] = [];
    for (let n = 1; n <= MOST; n++) {
      const [text, expected] = WRITTEN_FORMS[form]!(n);
      const read = parseDose(text);
      if (!sameReading(read, expected)) {
        misread.push(`'${text}' read as ${JSON.stringify(read)}`);
      }
    }
    expect(misread.slice(0, 5), `${misread.length} of ${MOST} misread`).toEqual([]);
  });

  it.each([',', ' '])('reads no number grouped with "%s" where no thousands end', (separator) => {
    const read: string[] = [];
    for (let n = 10; n <= MOST; n++) {
      const digits = String(n);
      for (let at = 1; at < digits.length; at++) {
        if (digits.length - at === 3) {
          continue; // "1,500" and "1 500": a group of thousands
        }
        const text = `${digits.slice(0, at)}${separator}${digits.slice(at)} mg`;
        if (parseDose(text) !== null) {
          read.push(text);
        }
      }
    }
    expect(read.slice(0, 5), `${read.length} read`).toEqual([]);
  });

  it.each(['mg/kg', 'mg / kg', 'mg per kg', 'mcg/kg', 'mg/kg/day'])('reads no dose in %s as a flat dose', (unit) => {
    const read = Array.from({ length: MOST }, (_, i) => `${i + 1} ${unit}`).filter((text) => parseDose(text) !== null);
    expect(read.slice(0, 5), `${read.length} read`).toEqual([]);
  });

  it.each(Object.entries(server.doses))('reads the dose %j as the server does', (dose, reading) => {
    expect(sameReading(parseDose(dose), reading), `read as ${JSON.stringify(parseDose(dose))}`).toBe(true);
  });

  it.each(Object.entries(server.strengths))('reads the strength %j as the server does', (strength, mg) => {
    const read = parseStrengthMg(strength);
    expect(read.length, `read as ${JSON.stringify(read)}`).toBe(mg.length);
    read.forEach((value, i) => expect(value).toBeCloseTo(mg[i]!, 9));
  });

  it.each(Object.entries(server.frequencies))('reads the frequency %j as the server does', (frequency, perDay) => {
    const read = parseCustomFrequency(frequency);
    if (perDay === null) {
      expect(read).toBeNull();
    } else {
      expect(read).toBeCloseTo(perDay, 9);
    }
  });
});

describe('parseDose', () => {
  it.each([
    ['1 tab', { value: 1, unit: 'count' }],
    ['2 caps', { value: 2, unit: 'count' }],
    ['½', { value: 0.5, unit: 'count' }],
    ['1½ tab', { value: 1.5, unit: 'count' }],
    ['500 mg', { value: 500, unit: 'mg' }],
    ['1 g', { value: 1000, unit: 'mg' }],
    ['250mcg', { value: 0.25, unit: 'mg' }],
    ['5 ml', { value: 5, unit: 'ml' }],
    ['2 puffs', { value: 2, unit: 'other' }],
    ['1/2 tab', { value: 0.5, unit: 'count' }],
    ['1,500 mg', { value: 1500, unit: 'mg' }],
    ['1 tab after food', { value: 1, unit: 'count' }],
  ])('%s', (input, expected) => {
    expect(parseDose(input)).toEqual(expected);
  });

  it('returns null for empty or unreadable text', () => {
    expect(parseDose('')).toBeNull();
    expect(parseDose('as directed')).toBeNull();
    expect(parseDose('1/0 tab')).toBeNull();
  });

  it.each(['15 mg/kg', '15 mg per kg', '500 mg/5 ml', '1-2 tabs', '1 to 2 tabs', '2 x 500 mg', '1,50 mg'])(
    'returns null for %s rather than reading only its start',
    (input) => {
      expect(parseDose(input)).toBeNull();
    },
  );
});

describe('frequency', () => {
  it.each([
    ['1-0-1', 2],
    ['2-0-2', 4],
    ['1-1-1-1', 4],
    ['8 hourly', 3],
    ['q6h', 4],
    ['every 12 hours', 2],
    ['alternate day', 0.5],
    ['twice a week', 2 / 7],
    ['once a week', 1 / 7],
    ['daily', 1],
    ['three times daily', 3],
    ['four times daily', 4],
  ])('custom %s → %d a day', (text, expected) => {
    expect(parseCustomFrequency(text)).toBeCloseTo(expected, 6);
  });

  it('knows the standard frequencies and leaves SOS open', () => {
    expect(dosesPerDay('OD')).toBe(1);
    expect(dosesPerDay('BD')).toBe(2);
    expect(dosesPerDay('TDS')).toBe(3);
    expect(dosesPerDay('QID')).toBe(4);
    expect(dosesPerDay('HS')).toBe(1);
    expect(dosesPerDay('SOS')).toBeNull();
    expect(dosesPerDay('SOS', null, 3)).toBe(3);
    expect(dosesPerDay('Custom', 'whenever')).toBeNull();
  });

  it('labels options with their meaning', () => {
    expect(frequencyOptionLabel('BD')).toBe('BD – twice a day');
    expect(frequencyOptionLabel('Custom')).toContain('1-0-1');
  });
});

describe('parseStrengthMg', () => {
  it('reads single and combination strengths', () => {
    expect(parseStrengthMg('500 mg')).toEqual([500]);
    expect(parseStrengthMg('400 mg + 325 mg')).toEqual([400, 325]);
    expect(parseStrengthMg('400/325 mg')).toEqual([400, 325]);
    expect(parseStrengthMg('1 g')).toEqual([1000]);
  });

  it('ignores liquids, IU and percentages', () => {
    expect(parseStrengthMg('250 mg/5 ml')).toEqual([]);
    expect(parseStrengthMg('60000 IU')).toEqual([]);
    expect(parseStrengthMg('1%')).toEqual([]);
    expect(parseStrengthMg(null)).toEqual([]);
  });
});

describe('quantityToDispense', () => {
  it('multiplies units, doses a day and days', () => {
    expect(quantityToDispense('1 tab', '500 mg', 'BD', null, null, 5)).toBe(10);
    expect(quantityToDispense('2 tabs', null, 'TDS', null, null, 3)).toBe(18);
    expect(quantityToDispense('1 tab', null, 'Custom', '1-0-1', null, 7)).toBe(14);
  });

  it('converts a mg dose into tablets of the given strength, including halves', () => {
    expect(quantityToDispense('500 mg', '500 mg', 'TDS', null, null, 5)).toBe(15);
    expect(quantityToDispense('250 mg', '500 mg', 'BD', null, null, 5)).toBe(5);
    expect(quantityToDispense('300 mg', '500 mg', 'BD', null, null, 5)).toBeNull();
  });

  it('rounds up and avoids floating point surprises on weekly schedules', () => {
    expect(quantityToDispense('½ tab', null, 'OD', null, null, 5)).toBe(3);
    expect(quantityToDispense('1 tab', null, 'Weekly', null, null, 28)).toBe(4);
    expect(quantityToDispense('1 tab', null, 'Weekly', null, null, 30)).toBe(5);
    expect(quantityToDispense('1 tab', null, 'Custom', 'once a week', null, 28)).toBe(4);
  });

  it('dispenses a single dose for STAT', () => {
    expect(quantityToDispense('2 tabs', null, 'STAT', null, null, 1)).toBe(2);
  });

  it('leaves liquids, SOS and unreadable doses to the doctor', () => {
    expect(quantityToDispense('5 ml', null, 'TDS', null, null, 5)).toBeNull();
    expect(quantityToDispense('1 tab', null, 'SOS', null, null, 3)).toBeNull();
    expect(quantityToDispense('as directed', null, 'OD', null, null, 3)).toBeNull();
    expect(quantityToDispense('1 tab', null, 'OD', null, null, 0)).toBeNull();
  });
});

describe('directions', () => {
  it('builds readable one-line directions', () => {
    expect(directionsText({ dose: '1 tab', frequency: 'BD', durationDays: 5, instructions: 'After food' })).toBe(
      '1 tab · twice a day (BD) · 5 days · after food',
    );
    expect(
      directionsText({ dose: '1 tab', frequency: 'Custom', customFrequency: '1-0-1', durationDays: 28, route: 'Oral' }),
    ).toBe('1 tab · 1-0-1 · 4 weeks');
    expect(directionsText({ dose: '1 g', frequency: 'STAT', durationDays: 1, route: 'IV' })).toBe(
      '1 g · immediately, once (STAT) · IV',
    );
  });

  it('formats durations', () => {
    expect(durationText(1)).toBe('1 day');
    expect(durationText(10)).toBe('10 days');
    expect(durationText(21)).toBe('3 weeks');
    expect(durationText(0)).toBe('');
  });

  it('suggests a unit for the quantity', () => {
    expect(quantityUnit('Tablet', '1 tab')).toBe('tabs');
    expect(quantityUnit('Syrup', '5 ml')).toBe('bottles');
    expect(quantityUnit(null, '1 tab')).toBe('units');
  });
});
