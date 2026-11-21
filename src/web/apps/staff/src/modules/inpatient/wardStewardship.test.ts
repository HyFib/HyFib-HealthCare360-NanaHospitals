import { describe, expect, it } from 'vitest';
import { DOSE_HOLD_LABEL, type MedicationOrderDto, type WardAntimicrobialRequest } from './nursingApi';
import { orderAddedMessage, stewardshipState } from './wardStewardship';

const request = (more: Partial<WardAntimicrobialRequest> = {}): WardAntimicrobialRequest => ({
  approvalId: '0192a000-0000-7000-8000-00000000f101',
  antimicrobial: 'Meropenem',
  group: 'Watch',
  status: 'Pending',
  approvalDueBy: '2026-11-03T09:00:00Z',
  approvalOverdue: false,
  reviewDue: false,
  justified: false,
  decisionNotes: null,
  ...more,
});

describe('stewardshipState', () => {
  it('shows nothing for an order that is not a restricted antibiotic', () => {
    expect(stewardshipState(null)).toBeNull();
    expect(stewardshipState(undefined)).toBeNull();
  });

  it('says only the first doses go while it waits, and that none go once the 24 hours have passed', () => {
    expect(stewardshipState(request())).toMatchObject({ label: 'Awaiting stewardship approval', tone: 'warning' });
    expect(stewardshipState(request())?.detail).toContain('only the first doses go');
    const overdue = stewardshipState(request({ approvalOverdue: true }));
    expect(overdue).toMatchObject({ label: 'Approval overdue', tone: 'danger' });
    expect(overdue?.detail).toContain('no dose is charted');
  });

  it('shows the rejection with the team’s reason, and an approved course with its review', () => {
    const rejected = stewardshipState(request({ status: 'Rejected', decisionNotes: 'Ceftriaxone instead' }));
    expect(rejected).toMatchObject({ label: 'Not approved', tone: 'danger' });
    expect(rejected?.detail).toContain('Ceftriaxone instead');
    expect(stewardshipState(request({ status: 'Approved' }))).toMatchObject({ label: 'Approved', tone: 'success' });
    expect(stewardshipState(request({ status: 'Approved', reviewDue: true }))).toMatchObject({
      label: 'Review due',
      tone: 'informative',
    });
  });
});

describe('stewardshipState for a request with a refusal of its own', () => {
  it('says what the server said when the first doses never began, not that it waited 24 hours', () => {
    const state = stewardshipState(
      request({
        approvalOverdue: true,
        doseRefusal:
          'Inj. Meropenem 1 g was rejected by antimicrobial stewardship for this patient during this stay; no dose goes before the team approves it again.',
      }),
    );
    expect(state?.detail).toContain('for this patient during this stay');
    expect(state?.detail).toContain('no dose is charted until it is approved');
    expect(state?.detail).not.toContain('more than 24 hours');
  });

  it('shows an approval whose days are over, or stopped at its review, as over, in the server’s words', () => {
    const over = stewardshipState(
      request({
        status: 'Approved',
        doseRefusal:
          'Inj. Meropenem 1 g was approved by antimicrobial stewardship for 5 days, and they are over. The doctor asks the team again to go on with it.',
      }),
    );
    expect(over).toMatchObject({ label: 'Approval over', tone: 'danger' });
    expect(over?.detail).toContain('they are over');
    expect(stewardshipState(request({ status: 'Approved', doseRefusal: null }))).toMatchObject({ label: 'Approved' });
  });

  it('shows a request withdrawn when its order stopped, and why no dose of the line goes', () => {
    expect(stewardshipState(request({ status: 'Withdrawn' }))).toMatchObject({
      label: 'Request withdrawn',
      tone: 'informative',
    });
    expect(stewardshipState(request({ status: 'Withdrawn' }))?.detail).toContain('withdrawn when its order ended');
    const covered = stewardshipState(
      request({
        status: 'Withdrawn',
        doseRefusal:
          'Inj. Meropenem 1 g is a restricted antibiotic (Watch) and the patient has no stewardship approval for it.',
      }),
    );
    expect(covered?.detail).toContain('no stewardship approval');
  });

  it('labels the hold a due list shows for such a dose', () => {
    expect(DOSE_HOLD_LABEL['ams.approval_required']).toBe('Held: antimicrobial stewardship approval needed');
  });
});

const order = (more: Partial<MedicationOrderDto> = {}): MedicationOrderDto =>
  ({
    drugName: 'Inj. Meropenem 1 g',
    startAt: '2026-11-02T09:00:00Z',
    isAsNeeded: false,
    awaitingCountersignature: false,
    dosesHeld: false,
    countersignDueAt: null,
    orderedByName: 'Dr. Meera Iyer',
    stewardship: null,
    ...more,
  }) as MedicationOrderDto;

const show = (iso: string) => `<${iso}>`;

describe('orderAddedMessage', () => {
  it('keeps the plain messages for a medicine that is not a restricted antibiotic', () => {
    expect(orderAddedMessage(order(), show)).toBe('The next 24 hours of doses are scheduled.');
    expect(orderAddedMessage(order({ isAsNeeded: true }), show)).toBe('Record each dose when it is given.');
    expect(orderAddedMessage(order({ awaitingCountersignature: true, dosesHeld: true }), show)).toBe(
      'No dose is given until Dr. Meera Iyer countersigns it.',
    );
  });

  it('says what the stewardship request means, with its due time', () => {
    const message = orderAddedMessage(order({ stewardship: request() }), show);
    expect(message).toContain('only the first doses go until the stewardship team approves it');
    expect(message).toContain('Approval due by <2026-11-03T09:00:00Z>.');
  });

  it('says both for a verbal order of a restricted antibiotic: the stewardship request and the countersignature', () => {
    const message = orderAddedMessage(
      order({ stewardship: request(), awaitingCountersignature: true, dosesHeld: true }),
      show,
    );
    expect(message).toContain('only the first doses go');
    expect(message).toContain('No dose is given until Dr. Meera Iyer countersigns it.');
    const later = orderAddedMessage(
      order({
        stewardship: request(),
        awaitingCountersignature: true,
        dosesHeld: false,
        countersignDueAt: '2026-11-02T10:00:00Z',
      }),
      show,
    );
    expect(later).toContain('Dr. Meera Iyer countersigns it by <2026-11-02T10:00:00Z>.');
  });

  it('gives no due time for a request that is already overdue or decided', () => {
    expect(orderAddedMessage(order({ stewardship: request({ approvalOverdue: true }) }), show)).not.toContain(
      'Approval due by',
    );
    expect(orderAddedMessage(order({ stewardship: request({ status: 'Rejected' }) }), show)).not.toContain(
      'Approval due by',
    );
  });
});
