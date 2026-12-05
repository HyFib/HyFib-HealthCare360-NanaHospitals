import { describe, expect, it } from 'vitest';
import {
  alertsToShow,
  dispensingAlertsFromProblem,
  formMismatchFromProblem,
  orderRequiredAlertsFromProblem,
  overrideReasonProblem,
  reasonToSend,
  splitAlerts,
  type DispensingAlert,
} from './dispensingSafety';

const allergy: DispensingAlert = {
  key: 'class-allergy:penicillins:x',
  kind: 'ClassAllergy',
  severity: 'Major',
  isBlocking: true,
  message:
    'ALLERGY: Amoxicillin 500 mg Capsule belongs to Penicillins; the patient is allergic to Penicillins (ANAPHYLAXIS).',
  detail: null,
};

const duplicate: DispensingAlert = {
  key: 'duplicate:paracetamol:x:y',
  kind: 'DuplicateTherapy',
  severity: 'Moderate',
  isBlocking: false,
  message: 'Duplicate therapy: paracetamol is in both A and B.',
  detail: null,
};

describe('the dispensing safety check', () => {
  it('reads the findings a refill or sale was refused with, blocking ones first, and nothing from another refusal', () => {
    expect(dispensingAlertsFromProblem('pharmacy.safety_block', [duplicate, allergy, { unrelated: true }])).toEqual([
      allergy,
      duplicate,
    ]);
    expect(dispensingAlertsFromProblem('pharmacy.safety_block', undefined)).toEqual([]);
    expect(dispensingAlertsFromProblem('medication.safety_block', [allergy])).toBeNull();
    expect(dispensingAlertsFromProblem(undefined, [allergy])).toBeNull();
  });

  it('reads the findings of a medicine refused for want of a doctor’s order, blocking ones first, and nothing else', () => {
    expect(
      orderRequiredAlertsFromProblem('medication.order_required', [duplicate, allergy, { unrelated: true }]),
    ).toEqual([allergy, duplicate]);
    expect(orderRequiredAlertsFromProblem('medication.order_required', undefined)).toEqual([]);
    expect(orderRequiredAlertsFromProblem('pharmacy.safety_block', [allergy])).toBeNull();
    expect(orderRequiredAlertsFromProblem('medication.safety_block', [allergy])).toBeNull();
    expect(dispensingAlertsFromProblem('medication.order_required', [allergy])).toBeNull();
  });

  it('reads the line and both forms a substitute was refused for', () => {
    expect(
      formMismatchFromProblem('pharmacy.substitution_form_mismatch', {
        queueLineId: 'line-1',
        prescribed: 'tablet (SR)',
        dispensed: 'tablet (no release marker)',
      }),
    ).toEqual({ queueLineId: 'line-1', prescribed: 'tablet (SR)', dispensed: 'tablet (no release marker)' });
    expect(formMismatchFromProblem('pharmacy.substitution_form_mismatch', {})).toEqual({
      queueLineId: null,
      prescribed: 'the form prescribed',
      dispensed: 'the form chosen',
    });
    expect(formMismatchFromProblem('pharmacy.substitution_consent', { queueLineId: 'line-1' })).toBeNull();
    expect(formMismatchFromProblem('pharmacy.substitution_form_mismatch', null)).toBeNull();
  });

  it('takes a clinical reason of ten characters or more, and sends it only when the check asked for one', () => {
    expect(overrideReasonProblem('Checked', 'dispensing it')).toBe(
      'Give the clinical reason for dispensing it (at least 10 characters).',
    );
    expect(overrideReasonProblem('   Tolerated   ', 'dispensing it')).toBe(
      'Give the clinical reason for dispensing it (at least 10 characters).',
    );
    expect(overrideReasonProblem('Tolerated it last month', 'dispensing it')).toBeNull();
    expect(reasonToSend(true, '  Tolerated it last month ')).toBe('Tolerated it last month');
    expect(reasonToSend(false, 'Tolerated it last month')).toBeNull();
    expect(reasonToSend(true, '   ')).toBeNull();
  });

  it('splits what stops a hand-over, which asks for a reason, from the warnings, which do not', () => {
    const acknowledged: DispensingAlert = {
      ...allergy,
      key: 'class-allergy:penicillins:y',
      isBlocking: false,
      acknowledgedAtSigning: true,
    };
    expect(splitAlerts([duplicate, allergy, acknowledged])).toEqual({
      blocking: [allergy],
      warnings: [duplicate, acknowledged],
    });
    expect(splitAlerts([])).toEqual({ blocking: [], warnings: [] });
  });

  it('shows the findings of a refusal only for the medicines it was refused for, else what the check found first', () => {
    const checked = { checked: true, isBlocked: false, alerts: [duplicate] };
    const refused = { key: '["patient-1",["item-1"]]', alerts: [allergy, duplicate] };

    expect(alertsToShow(refused, '["patient-1",["item-1"]]', checked)).toEqual([allergy, duplicate]);
    // Another customer or another medicine: the check before the sale, not the old refusal.
    expect(alertsToShow(refused, '["patient-1",["item-2"]]', checked)).toEqual([duplicate]);
    expect(alertsToShow(null, 'any', checked)).toEqual([duplicate]);
    // The check not run, failed, or still running: nothing yet (the hand-over is checked again on the server).
    expect(alertsToShow(null, 'any', undefined)).toEqual([]);
  });
});
