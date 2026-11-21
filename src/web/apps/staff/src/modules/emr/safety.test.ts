import { describe, expect, it } from 'vitest';
import {
  affectedDrugs,
  alertKindLabel,
  alertsFromProblem,
  doseLimitLoosens,
  interactionLoosens,
  emptyDecision,
  groupAlerts,
  signBlockers,
  signRequirements,
  telemedicineRefusalsFromProblem,
  toSignRequest,
  type SafetyAlert,
} from './safety';

function alert(partial: Partial<SafetyAlert> & Pick<SafetyAlert, 'key'>): SafetyAlert {
  return {
    kind: 'Interaction',
    severity: 'Moderate',
    isBlocking: false,
    message: partial.key,
    detail: null,
    itemIds: [],
    ...partial,
  };
}

const allergy = alert({
  key: 'allergy:amox',
  kind: 'Allergy',
  severity: 'Major',
  isBlocking: true,
  message: 'Amoxicillin: patient is allergic to penicillin',
  itemIds: ['i1'],
});
const maxDose = alert({
  key: 'dose:paracetamol',
  kind: 'MaxDose',
  severity: 'Major',
  isBlocking: true,
  message: 'Paracetamol above 4 g a day',
  itemIds: ['i2'],
});
const duplicate = alert({
  key: 'dup:ibuprofen',
  kind: 'DuplicateTherapy',
  severity: 'Moderate',
  message: 'Two NSAIDs',
  itemIds: ['i2', 'i3'],
});
const minor = alert({
  key: 'dose:unverified',
  kind: 'DoseUnverified',
  severity: 'Minor',
  message: 'Dose could not be computed',
});
const controlled = alert({
  key: 'controlled:alprazolam',
  kind: 'ControlledDrug',
  severity: 'Info',
  message: 'Alprazolam is Schedule H1',
});

describe('groupAlerts', () => {
  it('separates blocking alerts, warnings and controlled medicines, most severe first', () => {
    const grouped = groupAlerts([minor, controlled, duplicate, maxDose, allergy]);
    expect(grouped.blocking.map((a) => a.key)).toEqual(['allergy:amox', 'dose:paracetamol']);
    expect(grouped.warnings.map((a) => a.key)).toEqual(['dup:ibuprofen', 'dose:unverified']);
    expect(grouped.controlled.map((a) => a.key)).toEqual(['controlled:alprazolam']);
  });

  it('removes duplicate alerts by key', () => {
    expect(groupAlerts([allergy, { ...allergy }]).blocking).toHaveLength(1);
  });
});

describe('sign requirements', () => {
  it('needs nothing when the check is clean', () => {
    const requirements = signRequirements(groupAlerts([]), false);
    expect(signBlockers(requirements, emptyDecision)).toEqual([]);
    expect(toSignRequest(requirements, emptyDecision, 7)).toEqual({
      overrideReason: null,
      acknowledgeWarnings: false,
      confirmControlledDrugs: false,
      version: 7,
    });
  });

  it('asks for an override reason of at least 10 characters for blocking alerts', () => {
    const requirements = signRequirements(groupAlerts([allergy]), false);
    expect(requirements.needsOverride).toBe(true);
    expect(signBlockers(requirements, emptyDecision)[0]).toContain('clinical reason');
    expect(signBlockers(requirements, { ...emptyDecision, overrideReason: '  too short ' })[0]).toContain('9 so far');
    expect(signBlockers(requirements, { ...emptyDecision, overrideReason: '  benefit outweighs risk  ' })).toEqual([]);
    expect(signBlockers(requirements, { ...emptyDecision, overrideReason: 'short' })[0]).toContain('5 so far');
  });

  it('asks for acknowledgement of warnings and confirmation of controlled medicines', () => {
    const requirements = signRequirements(groupAlerts([duplicate, controlled]), true);
    expect(signBlockers(requirements, emptyDecision)).toHaveLength(2);
    const decision = {
      overrideReason: 'ignored because nothing blocks',
      acknowledgeWarnings: true,
      confirmControlledDrugs: true,
    };
    expect(signBlockers(requirements, decision)).toEqual([]);
    expect(toSignRequest(requirements, decision, 3)).toEqual({
      overrideReason: null,
      acknowledgeWarnings: true,
      confirmControlledDrugs: true,
      version: 3,
    });
  });

  it("asks for the override reason when the prescriber's registration has lapsed, as for any blocking alert", () => {
    const registration = alert({
      key: 'registration:medical-council',
      kind: 'Registration',
      severity: 'Major',
      isBlocking: true,
      message:
        "REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026",
      itemIds: ['i1', 'i2'],
    });
    const grouped = groupAlerts([duplicate, registration]);
    expect(grouped.blocking).toEqual([registration]);
    expect(alertKindLabel.Registration).toBe("Prescriber's registration lapsed");
    const requirements = signRequirements(grouped, false);
    expect(signBlockers(requirements, { ...emptyDecision, acknowledgeWarnings: true })[0]).toContain('clinical reason');
    expect(
      toSignRequest(
        requirements,
        { ...emptyDecision, overrideReason: ' Renewal receipt seen today ', acknowledgeWarnings: true },
        2,
      ).overrideReason,
    ).toBe('Renewal receipt seen today');
  });

  it('treats controlled lines as needing confirmation even without an info alert', () => {
    expect(signRequirements(groupAlerts([]), true).needsControlledConfirmation).toBe(true);
  });

  it('sends the trimmed override reason only when something blocks', () => {
    const requirements = signRequirements(groupAlerts([allergy]), false);
    const request = toSignRequest(
      requirements,
      { ...emptyDecision, overrideReason: '  Tolerated amoxicillin in 2024 without reaction  ' },
      1,
    );
    expect(request.overrideReason).toBe('Tolerated amoxicillin in 2024 without reaction');
  });
});

describe('alertsFromProblem', () => {
  it('reads alerts from a safety stop', () => {
    expect(alertsFromProblem('prescription.safety_block', [allergy, { nonsense: true }])).toEqual([allergy]);
    expect(alertsFromProblem('prescription.warnings_unacknowledged', undefined)).toEqual([]);
  });

  it('ignores other errors', () => {
    expect(alertsFromProblem('prescription.not_prescriber', [allergy])).toBeNull();
    expect(alertsFromProblem(undefined, [allergy])).toBeNull();
  });
});

describe('affectedDrugs', () => {
  it('names the lines an alert refers to', () => {
    const items = [
      { id: 'i2', drugName: 'Dolo 650' },
      { id: 'i3', drugName: 'Brufen 400' },
    ];
    expect(affectedDrugs(duplicate, items)).toEqual(['Dolo 650', 'Brufen 400']);
    expect(affectedDrugs(minor, items)).toEqual([]);
  });
});

describe('loosening the drug-safety tables', () => {
  const major = { drugA: 'warfarin', drugB: 'aspirin', severity: 'Major' as const, isActive: true };
  const limit = { genericName: 'paracetamol', maxDailyDoseMg: 4000, route: 'oral', isActive: true };

  it('asks for approval to switch an interaction off, make it less severe or move it to other drugs', () => {
    expect(interactionLoosens(major, { ...major, isActive: false })).toBe(true);
    expect(interactionLoosens(major, { ...major, severity: 'Moderate' })).toBe(true);
    expect(interactionLoosens(major, { ...major, drugB: 'heparin' })).toBe(true);
  });

  it('saves at once an interaction made stricter, the same pair written the other way round, or one switched off already', () => {
    expect(interactionLoosens({ ...major, severity: 'Minor' }, major)).toBe(false);
    expect(interactionLoosens(major, { ...major, drugA: 'Aspirin ', drugB: 'Warfarin' })).toBe(false);
    expect(interactionLoosens({ ...major, isActive: false }, { ...major, isActive: false, severity: 'Minor' })).toBe(
      false,
    );
  });

  it('asks for approval to raise a maximum dose, switch it off or check fewer routes', () => {
    expect(doseLimitLoosens(limit, { ...limit, maxDailyDoseMg: 6000 })).toBe(true);
    expect(doseLimitLoosens(limit, { ...limit, isActive: false })).toBe(true);
    expect(doseLimitLoosens(limit, { ...limit, route: 'iv' })).toBe(true);
    expect(doseLimitLoosens({ ...limit, route: null }, limit)).toBe(true);
  });

  it('saves at once a maximum dose lowered or checked on every route', () => {
    expect(doseLimitLoosens(limit, { ...limit, maxDailyDoseMg: 3000 })).toBe(false);
    expect(doseLimitLoosens(limit, { ...limit, route: '' })).toBe(false);
  });
});

describe('a teleconsultation refusing medicines', () => {
  const refused = {
    telemedicine: [
      {
        name: 'Amoxicillin 500 mg',
        list: 'B',
        code: 'prescription.telemedicine_list_b_needs_follow_up',
        reason: 'Only a follow-up.',
      },
      { name: 'Morphine 10 mg', list: 'Prohibited', code: 'prescription.telemedicine_prohibited', reason: 'Never.' },
      { name: 42 },
    ],
    consult: { byVideo: false, isFollowUp: false },
  };

  it('lists each medicine refused, with its list and why', () => {
    expect(telemedicineRefusalsFromProblem('prescription.telemedicine_prohibited', refused)).toEqual([
      refused.telemedicine[0],
      refused.telemedicine[1],
    ]);
  });

  it('is not a telemedicine refusal for another code, or without the list', () => {
    expect(telemedicineRefusalsFromProblem('prescription.safety_block', refused)).toBeNull();
    expect(telemedicineRefusalsFromProblem('prescription.telemedicine_unlisted', null)).toBeNull();
    expect(telemedicineRefusalsFromProblem(undefined, refused)).toBeNull();
  });
});
