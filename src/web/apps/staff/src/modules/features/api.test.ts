import { describe, expect, it } from 'vitest';
import {
  blockedReason,
  changedMessage,
  featureNames,
  featureSections,
  stateLabel,
  turnOffQuestion,
  type FeatureDto,
} from './api';

const video = {
  name: 'Video consultations',
  whenOff: 'Video consultations disappear from the menus and nobody can join one.',
};

function feature(code: string, name: string, section: string, enabled: boolean, needs: string[] = []): FeatureDto {
  return {
    key: `features.${code}`,
    code,
    name,
    description: '',
    whenOff: '',
    defaultEnabled: true,
    enabled,
    section,
    sectionName: section.toUpperCase(),
    needs,
    neededBy: [],
    endpoints: 0,
    version: null,
  };
}

/** The switches as the server gives them, each with the switches that need it. */
function catalogue(...features: FeatureDto[]): FeatureDto[] {
  return features.map((f) => ({
    ...f,
    neededBy: features.filter((other) => other.needs.includes(f.code)).map((o) => o.code),
  }));
}

function byCode(features: FeatureDto[], code: string): FeatureDto {
  const found = features.find((f) => f.code === code);
  if (!found) throw new Error(`The test list has no switch ${code}.`);
  return found;
}

describe('feature switch words', () => {
  it('asks before turning a feature off, saying what stops', () => {
    expect(turnOffQuestion(video)).toEqual({
      title: 'Turn off video consultations?',
      body: 'Video consultations disappear from the menus and nobody can join one. You can turn it back on here at any time.',
      confirmLabel: 'Turn off',
    });
    expect(turnOffQuestion({ name: 'Patient portal', whenOff: 'Patients cannot sign in.' }).title).toBe(
      'Turn off patient portal?',
    );
  });

  it('says what changed', () => {
    expect(changedMessage(video, false)).toBe('Video consultations turned off');
    expect(changedMessage(video, true)).toBe('Video consultations turned on');
  });

  it('labels a switch On or Off', () => {
    expect(stateLabel(true)).toBe('On');
    expect(stateLabel(false)).toBe('Off');
  });

  it('names switches as the server does', () => {
    const switches = [
      { code: 'frontOffice', name: 'Front office' },
      { code: 'billing', name: 'Billing' },
      { code: 'emr', name: 'EMR and e-prescribing' },
      { code: 'wards', name: 'Wards, beds and nursing' },
      { code: 'doctorFees', name: 'Doctor fees' },
    ];
    expect(featureNames([], switches)).toBe('');
    expect(featureNames(['billing'], switches)).toBe('Billing');
    expect(featureNames(['frontOffice', 'billing'], switches)).toBe('Front office and Billing');
    expect(featureNames(['frontOffice', 'billing', 'doctorFees'], switches)).toBe(
      'Front office, Billing and Doctor fees',
    );
    // A name with an "and" or a comma of its own: kept apart with semicolons.
    expect(featureNames(['doctorFees', 'emr', 'wards'], switches)).toBe(
      'Doctor fees; EMR and e-prescribing; and Wards, beds and nursing',
    );
    // A code the list does not have is named by its code.
    expect(featureNames(['mortuary'], switches)).toBe('mortuary');
  });
});

describe('feature sections', () => {
  it('keeps the sections, and the switches in each, in the order the server gives', () => {
    const sections = featureSections([
      feature('stores', 'Stores', 'pharmacyAndStores', true),
      feature('pharmacy', 'Pharmacy', 'pharmacyAndStores', true),
      feature('billing', 'Billing', 'billingAndFinance', true),
      feature('assets', 'Assets', 'pharmacyAndStores', true),
    ]);

    expect(sections.map((s) => [s.code, s.name, s.features.map((f) => f.code)])).toEqual([
      ['pharmacyAndStores', 'PHARMACYANDSTORES', ['stores', 'pharmacy', 'assets']],
      ['billingAndFinance', 'BILLINGANDFINANCE', ['billing']],
    ]);
  });
});

describe('what holds a switch', () => {
  it('holds a switch off until everything it needs is on', () => {
    const switches = catalogue(
      feature('frontOffice', 'Front office', 'patientServices', false),
      feature('billing', 'Billing', 'billingAndFinance', true),
      feature('healthCheckups', 'Health check-ups', 'patientServices', false, ['frontOffice', 'billing']),
    );

    expect(blockedReason(byCode(switches, 'healthCheckups'), switches)).toBe('Turn on Front office first.');
    expect(blockedReason(byCode(switches, 'frontOffice'), switches)).toBeNull();
    const allOff = switches.map((f) => ({ ...f, enabled: false }));
    expect(blockedReason(byCode(allOff, 'healthCheckups'), allOff)).toBe('Turn on Front office and Billing first.');
  });

  it('holds a switch on while something that needs it is on', () => {
    const switches = catalogue(
      feature('frontOffice', 'Front office', 'patientServices', true),
      feature('appointments', 'Appointments', 'patientServices', true, ['frontOffice']),
      feature('emergency', 'Emergency', 'clinical', true, ['frontOffice']),
    );

    expect(blockedReason(byCode(switches, 'frontOffice'), switches)).toBe('Turn off Appointments and Emergency first.');
    expect(blockedReason(byCode(switches, 'appointments'), switches)).toBeNull();
    const appointmentsOff = switches.map((f) => (f.code === 'appointments' ? { ...f, enabled: false } : f));
    expect(blockedReason(byCode(appointmentsOff, 'frontOffice'), appointmentsOff)).toBe('Turn off Emergency first.');
  });
});
