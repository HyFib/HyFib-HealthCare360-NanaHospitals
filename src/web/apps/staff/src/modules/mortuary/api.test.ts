import { describe, expect, it } from 'vitest';
import {
  clearanceFromForm,
  clearanceProblems,
  EMPTY_CLEARANCE,
  EMPTY_TAG,
  isPlaceholderText,
  needsPoliceClearance,
  parseSlotCodes,
  releaseProblems,
  tagFromForm,
  tagProblems,
} from './api';

const CLEARANCE = {
  station: 'B2 Ashok Nagar',
  caseNumber: '211/2026',
  officerName: 'SI Kannan',
  officerNumber: '4521',
  date: '2026-11-01',
};
const TAG = { tagNumber: 'NHMB2600001', uhid: 'NH26000201', name: '', ageYears: '' };
const NAME_TAG = { tagNumber: 'NHMB2600001', uhid: '', name: 'Unknown male, about 40', ageYears: '40' };
const empty = {
  receivedBy: 'Suresh Kumar',
  relationship: '',
  idProof: '',
  clearance: EMPTY_CLEARANCE,
  tag: TAG,
};
const patientBody = { isMlc: false, identified: true, patientId: 'p1', ageYears: 74 };
const strangerBody = { isMlc: true, identified: false, patientId: null, ageYears: 40 };
const issued = {
  mccdRequiredFor: ['Relatives', 'BodyDonation'] as ('Relatives' | 'BodyDonation')[],
  mccd: { serialNumber: 'D-1', settled: true, words: 'D-1, confirmed' },
};

const clean = (problems: Record<string, string | null>) => Object.values(problems).every((p) => p === null);

describe('releasing a body', () => {
  it('to relatives needs their relationship and identity proof, and police clearance if medico-legal', () => {
    const problems = releaseProblems({ ...patientBody, isMlc: true }, { ...empty, to: 'Relatives' });
    expect(problems.relationship).not.toBeNull();
    expect(problems.idProof).not.toBeNull();
    expect(problems.clearanceStation).not.toBeNull();
    expect(
      clean(releaseProblems(patientBody, { ...empty, to: 'Relatives', relationship: 'Son', idProof: 'Aadhaar' })),
    ).toBe(true);
  });

  it('never donates a medico-legal body or hands an unidentified one to relatives', () => {
    expect(releaseProblems({ ...patientBody, isMlc: true }, { ...empty, to: 'BodyDonation' }).to).toMatch(/cannot/);
    expect(releaseProblems({ ...patientBody, identified: false }, { ...empty, to: 'Relatives' }).to).toMatch(
      /unidentified/,
    );
  });

  it('on the police’s clearance only with a second member of staff witnessing (maker-checker, slice 9)', () => {
    const cleared = {
      ...empty,
      to: 'Relatives' as const,
      relationship: 'Son',
      idProof: 'Aadhaar',
      clearance: CLEARANCE,
    };
    const mlc = { ...patientBody, isMlc: true };
    expect(releaseProblems(mlc, cleared).witness).toMatch(/witnesses/);
    expect(clean(releaseProblems(mlc, { ...cleared, witnessed: true }))).toBe(true);
    expect(needsPoliceClearance({ isMlc: false }, 'Municipality')).toBe(true);
    expect(needsPoliceClearance({ isMlc: true }, 'PoliceForPostMortem')).toBe(false);
    expect(releaseProblems(patientBody, { ...cleared, clearance: EMPTY_CLEARANCE }).witness).toBeNull();
  });

  it('to the municipality only on police clearance; to the police on the officer’s details', () => {
    expect(
      releaseProblems({ ...strangerBody, isMlc: false }, { ...empty, tag: NAME_TAG, to: 'Municipality' })
        .clearanceCaseNumber,
    ).not.toBeNull();
    expect(releaseProblems(strangerBody, { ...empty, tag: NAME_TAG, to: 'PoliceForPostMortem' }).idProof).toMatch(
      /officer/,
    );
  });

  it('a patient who died here goes to relatives or for donation only once the MCCD is issued and confirmed', () => {
    const asked = { ...empty, to: 'Relatives' as const, relationship: 'Son', idProof: 'Aadhaar' };
    expect(releaseProblems(patientBody, { ...asked, check: { ...issued, mccd: null } }).mccd).toMatch(/not issued/);
    expect(
      releaseProblems(patientBody, {
        ...asked,
        check: { ...issued, mccd: { serialNumber: 'D-1', settled: false, words: 'D-1, waiting for a second doctor' } },
      }).mccd,
    ).toMatch(/not confirmed/);
    expect(clean(releaseProblems(patientBody, { ...asked, check: issued }))).toBe(true);

    // The police take a medico-legal body without it, and a dialog not yet loaded does not block (the server decides).
    expect(
      releaseProblems(patientBody, {
        ...asked,
        to: 'PoliceForPostMortem',
        idProof: 'SI Kannan',
        check: { ...issued, mccd: null },
      }).mccd,
    ).toBeNull();
    expect(releaseProblems(patientBody, { ...asked, check: null }).mccd).toBeNull();
  });
});

describe('the tag on the body', () => {
  it('is read for its number and the patient’s UHID, or the name and age of a body with no patient record', () => {
    expect(clean(tagProblems(patientBody, TAG))).toBe(true);
    expect(tagProblems(patientBody, { ...TAG, tagNumber: ' ', uhid: '' })).toMatchObject({
      tagNumber: expect.stringMatching(/number/),
      uhid: expect.stringMatching(/UHID/),
    });
    expect(clean(tagProblems(strangerBody, NAME_TAG))).toBe(true);
    expect(tagProblems(strangerBody, { ...NAME_TAG, name: '', ageYears: '' })).toMatchObject({
      name: expect.any(String),
      ageYears: expect.stringMatching(/age/),
    });
    expect(tagProblems({ patientId: null, ageYears: null }, { ...NAME_TAG, ageYears: '' }).ageYears).toBeNull();
  });

  it('is sent as the tag number and the identifiers the body is matched on', () => {
    expect(tagFromForm(patientBody, TAG)).toEqual({
      tagNumber: 'NHMB2600001',
      uhid: 'NH26000201',
      name: null,
      ageYears: null,
    });
    expect(tagFromForm(strangerBody, NAME_TAG)).toEqual({
      tagNumber: 'NHMB2600001',
      uhid: null,
      name: 'Unknown male, about 40',
      ageYears: 40,
    });
    expect(EMPTY_TAG.tagNumber).toBe('');
  });
});

describe('a medico-legal death', () => {
  const cleared = { ...empty, to: 'Relatives' as const, relationship: 'Son', idProof: 'Aadhaar', clearance: CLEARANCE };

  it('is the police’s case when the body was brought dead or by the police', () => {
    const brought = { ...patientBody, patientId: null, source: 'BroughtDead' as const };
    expect(needsPoliceClearance(brought, 'Relatives')).toBe(true);
    expect(releaseProblems(brought, { ...empty, tag: NAME_TAG, to: 'Relatives' }).clearanceStation).not.toBeNull();
    expect(releaseProblems(brought, { ...cleared, tag: NAME_TAG }).witness).toMatch(/witnesses/);
    expect(releaseProblems(brought, { ...empty, tag: NAME_TAG, to: 'BodyDonation' }).to).toMatch(/cannot be donated/);
    expect(needsPoliceClearance({ ...patientBody, source: 'InHospitalDeath' }, 'Relatives')).toBe(false);
  });

  it('is one the hospital’s own certificate calls medico-legal, whatever the body’s flag says', () => {
    const check = { ...issued, mccdRequiredFor: [], medicoLegal: true };
    expect(needsPoliceClearance(patientBody, 'Relatives', true)).toBe(true);
    expect(releaseProblems(patientBody, { ...empty, to: 'Relatives', check }).clearanceStation).not.toBeNull();
    expect(releaseProblems(patientBody, { ...cleared, check }).witness).toMatch(/witnesses/);
    expect(clean(releaseProblems(patientBody, { ...cleared, check, witnessed: true }))).toBe(true);
    expect(releaseProblems(patientBody, { ...empty, to: 'BodyDonation', check }).to).toMatch(/cannot be donated/);
  });

  it('has its clearance dated no earlier than the death, or the receipt where the time of death is not known', () => {
    const died = { ...patientBody, diedAt: '2026-10-22T04:00:00Z', receivedAt: '2026-10-25T04:00:00Z' };
    const mlc = { ...died, isMlc: true };
    expect(releaseProblems(mlc, { ...cleared, clearance: { ...CLEARANCE, date: '2026-10-21' } }).clearanceDate).toMatch(
      /before the death \(22-10-2026\)/,
    );
    expect(
      releaseProblems(mlc, { ...cleared, clearance: { ...CLEARANCE, date: '2026-10-22' } }).clearanceDate,
    ).toBeNull();
    const unknown = { ...mlc, diedAt: null };
    expect(
      releaseProblems(unknown, { ...cleared, clearance: { ...CLEARANCE, date: '2026-10-24' } }).clearanceDate,
    ).toMatch(/25-10-2026/);
  });
});

describe('the police’s clearance', () => {
  it('is each part meant: station, inquest or FIR number, officer, officer’s number and a date not in the future', () => {
    expect(clean(clearanceProblems(CLEARANCE))).toBe(true);
    expect(clearanceProblems(EMPTY_CLEARANCE)).toEqual({
      station: expect.any(String),
      caseNumber: expect.any(String),
      officerName: expect.any(String),
      officerNumber: expect.any(String),
      date: expect.any(String),
    });
    expect(clearanceProblems({ ...CLEARANCE, date: '2999-01-01' }).date).toMatch(/future/);
  });

  it('is never blank or placeholder text', () => {
    for (const text of ['N/A', 'xxx', '----', 'pending', 'TBD', 'nil', '  ']) {
      expect(isPlaceholderText(text)).toBe(true);
    }
    expect(isPlaceholderText('211/2026')).toBe(false);
    // A buckle number of one repeated digit is real; a run of one letter is not.
    expect(isPlaceholderText('111')).toBe(false);
    expect(isPlaceholderText('aaaa')).toBe(true);
    expect(clean(clearanceProblems({ ...CLEARANCE, station: 'B2', caseNumber: '111', officerNumber: '1111' }))).toBe(
      true,
    );
    expect(clearanceProblems({ ...CLEARANCE, station: 'N/A' }).station).not.toBeNull();
    expect(clearanceProblems({ ...CLEARANCE, caseNumber: 'pending' }).caseNumber).not.toBeNull();
    expect(clearanceProblems({ ...CLEARANCE, caseNumber: 'FIR' }).caseNumber).not.toBeNull();
    expect(clearanceProblems({ ...CLEARANCE, officerNumber: 'tbd' }).officerNumber).not.toBeNull();
  });

  it('is sent in parts, trimmed', () => {
    expect(clearanceFromForm({ ...CLEARANCE, station: ' B2 Ashok Nagar ' })).toEqual(CLEARANCE);
    expect(clearanceFromForm(EMPTY_CLEARANCE).date).toBeNull();
  });
});

describe('new slots', () => {
  it('are read one per line or comma-separated, in capitals, each once', () => {
    expect(parseSlotCodes('a-1\nA-2, a-1 ')).toEqual(['A-1', 'A-2']);
  });
});
