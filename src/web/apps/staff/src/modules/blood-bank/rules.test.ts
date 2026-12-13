import { describe, expect, it } from 'vitest';
import { REQUEST_STATUSES } from './api';
import {
  compatibilityText,
  haemovigilanceReportable,
  reactionLowers,
  compatibleDonorGroups,
  crossmatchValidity,
  expiryFor,
  expiryUrgency,
  freshSampleProblem,
  isCompatible,
  isRequestOpen,
  issueCheck,
  ownChecksReason,
  plasmaCompatible,
  redCellsCompatible,
  returnOutcome,
  sampleDrawProblem,
  sampleTooOldToCrossMatch,
  separationCheck,
  stockLevel,
  ttiState,
  wholeBloodCompatible,
  type IssueCheckInput,
} from './rules';

describe('ABO/Rh(D) compatibility table (mirrors BloodCompatibility)', () => {
  it('gives red cells by antigen and keeps Rh(D)-negative recipients on negative cells', () => {
    expect(redCellsCompatible('ONegative', 'ABPositive')).toBe(true);
    expect(redCellsCompatible('OPositive', 'ANegative')).toBe(false);
    expect(redCellsCompatible('ANegative', 'APositive')).toBe(true);
    expect(redCellsCompatible('BPositive', 'APositive')).toBe(false);
    expect(redCellsCompatible('ABNegative', 'ONegative')).toBe(false);
  });

  it('requires whole blood to be ABO-identical', () => {
    expect(wholeBloodCompatible('APositive', 'APositive')).toBe(true);
    expect(wholeBloodCompatible('ONegative', 'APositive')).toBe(false);
    expect(wholeBloodCompatible('APositive', 'ANegative')).toBe(false);
  });

  it('gives plasma by antibody: AB is the universal plasma donor', () => {
    expect(plasmaCompatible('ABNegative', 'OPositive')).toBe(true);
    expect(plasmaCompatible('OPositive', 'APositive')).toBe(false);
    expect(plasmaCompatible('APositive', 'ONegative')).toBe(true);
    expect(plasmaCompatible('BPositive', 'ABPositive')).toBe(false);
  });

  it('handles Bombay (Oh) recipients and donors', () => {
    expect(redCellsCompatible('ONegative', 'BombayNegative')).toBe(false);
    expect(redCellsCompatible('BombayNegative', 'BombayPositive')).toBe(true);
    expect(redCellsCompatible('BombayNegative', 'ANegative')).toBe(true);
    expect(plasmaCompatible('BombayPositive', 'APositive')).toBe(false);
    expect(plasmaCompatible('OPositive', 'BombayPositive')).toBe(true);
  });

  it('never matches an unknown group', () => {
    expect(isCompatible('PRBC', 'Unknown', 'APositive')).toBe(false);
    expect(isCompatible('FFP', 'ABPositive', 'Unknown')).toBe(false);
  });
});

describe('compatibility display helper', () => {
  it('lists the unit groups a patient may receive', () => {
    expect(compatibleDonorGroups('PRBC', 'APositive')).toEqual([
      'APositive',
      'ANegative',
      'OPositive',
      'ONegative',
      'BombayPositive',
      'BombayNegative',
    ]);
    expect(compatibleDonorGroups('PRBC', 'ONegative')).toEqual(['ONegative', 'BombayNegative']);
    expect(compatibleDonorGroups('WholeBlood', 'BPositive')).toEqual(['BPositive', 'BNegative']);
    expect(compatibleDonorGroups('FFP', 'OPositive')).toEqual([
      'APositive',
      'ANegative',
      'BPositive',
      'BNegative',
      'ABPositive',
      'ABNegative',
      'OPositive',
      'ONegative',
    ]);
    expect(compatibleDonorGroups('PlateletConcentrate', 'ABPositive')).toEqual(['ABPositive', 'ABNegative']);
    expect(compatibleDonorGroups('PRBC', 'Unknown')).toEqual([]);
  });

  it('explains the rule in words, and refuses to guess for an ungrouped patient', () => {
    expect(compatibilityText('PRBC', 'ONegative')).toMatch(
      /Compatible unit groups for a O− patient: O−, Bombay \(hh\)−\./,
    );
    expect(compatibilityText('FFP', 'Unknown')).toMatch(/Group the patient’s sample first/);
  });
});

describe('cross-match validity (72 hours from when the sample was drawn, as the server reckons it)', () => {
  // A sample drawn Monday 09:00 IST, cross-matched Wednesday 10:00 IST: the server says it stands until Thursday 09:00 IST,
  // not Saturday 10:00 (72 hours from the bench test).
  const drawn = '2026-11-16T03:30:00.000Z';
  const validUntil = '2026-11-19T03:30:00.000Z';
  const compatible = { result: 'Compatible' as const, isValid: true, validUntil };

  it('stands until the server’s limit, counted from the draw, with the hours left from it', () => {
    const wednesdayBench = Date.parse('2026-11-18T04:30:00.000Z');
    expect(crossmatchValidity(compatible, wednesdayBench)).toEqual({
      valid: true,
      expiresAt: validUntil,
      hoursLeft: 23,
    });
    expect(crossmatchValidity(compatible, Date.parse(validUntil) + 60_000).valid).toBe(false);
    expect(crossmatchValidity(compatible, wednesdayBench + 70 * 3_600_000).valid).toBe(false);
  });

  it('requires the server’s isValid, and a compatible result', () => {
    const now = Date.parse('2026-11-18T04:30:00.000Z');
    expect(crossmatchValidity({ ...compatible, isValid: false }, now).valid).toBe(false);
    expect(crossmatchValidity({ ...compatible, result: 'Incompatible' }, now).valid).toBe(false);
  });

  it('takes a fresh sample on a grouped request only when it was drawn after the request’s sample', () => {
    const current = '2026-11-16T03:30:00.000Z';
    expect(freshSampleProblem('2026-11-19T04:00:00.000Z', current)).toBeNull();
    expect(freshSampleProblem('2026-11-16T03:30:40.000Z', current)).toMatch(
      /the same sample grouped again changes nothing/,
    );
    expect(freshSampleProblem('2026-11-15T22:00:00.000Z', current)).toMatch(/an older tube does not replace it/);
    expect(freshSampleProblem('2026-11-15T22:00:00.000Z', null)).toBeNull();
  });

  it('knows a sample too old for a compatible result to be recorded on it', () => {
    expect(sampleTooOldToCrossMatch(drawn, Date.parse(drawn) + 72 * 3_600_000)).toBe(false);
    expect(sampleTooOldToCrossMatch(drawn, Date.parse(drawn) + 73 * 3_600_000)).toBe(true);
    expect(sampleTooOldToCrossMatch(null, Date.parse(drawn) + 100 * 3_600_000)).toBe(false);
  });
});

describe('issue gate (mirrors IssueCompatibility and BloodComponent.Issue)', () => {
  const base: IssueCheckInput = {
    component: 'PRBC',
    unitGroup: 'APositive',
    patientGroup: 'APositive',
    hasValidCompatibleCrossmatch: true,
    emergencyReleaseAuthorised: false,
    unitStatus: 'Reserved',
    unitExpired: false,
    ttiCleared: true,
    reservedForOtherRequest: false,
  };

  it('issues cross-matched compatible red cells', () => {
    expect(issueCheck(base)).toEqual({ allowed: true, emergency: false, reasons: [] });
  });

  it('refuses red cells without a valid cross-match', () => {
    const check = issueCheck({ ...base, hasValidCompatibleCrossmatch: false });
    expect(check.allowed).toBe(false);
    expect(check.reasons).toContain(
      'Red cells can only be issued against a compatible cross-match, valid for 72 hours from when the sample was drawn.',
    );
  });

  it('allows only O Rh(D)-negative packed red cells under emergency release', () => {
    const emergency = {
      ...base,
      hasValidCompatibleCrossmatch: false,
      emergencyReleaseAuthorised: true,
      patientGroup: 'Unknown' as const,
      unitStatus: 'Available' as const,
    };
    expect(issueCheck({ ...emergency, unitGroup: 'ONegative' })).toEqual({
      allowed: true,
      emergency: true,
      reasons: [],
    });
    expect(issueCheck({ ...emergency, unitGroup: 'OPositive' }).reasons).toContain(
      'Uncross-matched emergency release is limited to group O Rh(D)-negative packed red cells.',
    );
    expect(issueCheck({ ...emergency, component: 'WholeBlood', unitGroup: 'ONegative' }).allowed).toBe(false);
  });

  it('allows AB plasma for an ungrouped patient only under emergency release', () => {
    const plasma = {
      ...base,
      component: 'FFP' as const,
      hasValidCompatibleCrossmatch: false,
      patientGroup: 'Unknown' as const,
      unitStatus: 'Available' as const,
    };
    expect(issueCheck({ ...plasma, unitGroup: 'ABPositive' }).reasons).toContain(
      'Group the patient’s sample before issuing plasma, platelets or cryoprecipitate.',
    );
    expect(issueCheck({ ...plasma, unitGroup: 'ABPositive', emergencyReleaseAuthorised: true })).toEqual({
      allowed: true,
      emergency: true,
      reasons: [],
    });
    expect(issueCheck({ ...plasma, unitGroup: 'APositive', patientGroup: 'OPositive' }).allowed).toBe(true);
    expect(issueCheck({ ...plasma, unitGroup: 'OPositive', patientGroup: 'APositive' }).allowed).toBe(false);
  });

  it('never issues a unit on hold after a reaction to another unit of its donation', () => {
    expect(issueCheck({ ...base, unitStatus: 'Available', onHold: true }).reasons).toEqual([
      'This unit is on hold: another unit of the same donation caused a transfusion reaction. It is not issued until a blood bank officer releases the hold.',
    ]);
    expect(issueCheck({ ...base, onHold: false }).allowed).toBe(true);
  });

  it('never issues expired, unscreened or someone else’s units', () => {
    expect(issueCheck({ ...base, unitExpired: true }).allowed).toBe(false);
    expect(issueCheck({ ...base, ttiCleared: false, unitStatus: 'Quarantine' }).allowed).toBe(false);
    expect(issueCheck({ ...base, reservedForOtherRequest: true }).reasons).toContain(
      'This unit is reserved for another patient’s request.',
    );
  });

  it('keeps a unit whose results wait for a second officer, and a request whose grouping is held, from going out', () => {
    expect(issueCheck({ ...base, unitStatus: 'Quarantine' }).reasons).toEqual([
      'This unit’s screening results wait for a second officer’s verification (still in quarantine).',
    ]);
    expect(issueCheck({ ...base, hasValidCompatibleCrossmatch: false, groupingHeld: true }).reasons).toContain(
      'The patient’s group on this request differs from earlier requests: another officer groups a new sample before anything is issued.',
    );
    // Under the doctor's release, O Rh(D)-negative red cells still go while the grouping is held.
    expect(
      issueCheck({
        ...base,
        unitGroup: 'ONegative',
        patientGroup: 'Unknown',
        hasValidCompatibleCrossmatch: false,
        emergencyReleaseAuthorised: true,
        groupingHeld: true,
        unitStatus: 'Available',
      }),
    ).toEqual({ allowed: true, emergency: true, reasons: [] });
  });

  it('keeps group-specific blood back while a patient never grouped before waits for a second sample', () => {
    const waiting = { ...base, patientGroup: 'Unknown' as const, groupingHeld: true, awaitingSecondSample: true };
    expect(issueCheck({ ...waiting, hasValidCompatibleCrossmatch: false }).reasons).toEqual([
      'The patient has no blood group on record: a second, separately drawn sample confirms the group before group-specific blood is issued.',
      'Red cells can only be issued against a compatible cross-match, valid for 72 hours from when the sample was drawn.',
    ]);
    // The emergency release is not slowed: O Rh(D)-negative red cells and AB plasma still go.
    const released = {
      ...waiting,
      hasValidCompatibleCrossmatch: false,
      emergencyReleaseAuthorised: true,
      unitStatus: 'Available' as const,
    };
    expect(issueCheck({ ...released, unitGroup: 'ONegative' })).toEqual({
      allowed: true,
      emergency: true,
      reasons: [],
    });
    expect(issueCheck({ ...released, component: 'FFP', unitGroup: 'ABPositive' })).toEqual({
      allowed: true,
      emergency: true,
      reasons: [],
    });
    expect(issueCheck({ ...released, unitGroup: 'APositive' }).allowed).toBe(false);
    // On the doctor's override the grouping is no longer held: group-specific blood goes on its cross-match.
    expect(issueCheck({ ...base, awaitingSecondSample: true, groupingHeld: false }).allowed).toBe(true);
  });

  it('keeps group-specific blood back once two samples disagree, whatever was authorised on one', () => {
    const disagree = { ...base, patientGroup: 'Unknown' as const, groupingHeld: true, awaitingSecondSample: true };
    expect(issueCheck({ ...disagree, samplesDisagree: true }).reasons[0]).toBe(
      'Two samples of this patient grouped differently (possible wrong blood in tube): nothing group-specific is issued until a fresh sample groups the same as the first.',
    );
    // The emergency release still lets O Rh(D)-negative red cells go.
    expect(
      issueCheck({
        ...disagree,
        samplesDisagree: true,
        hasValidCompatibleCrossmatch: false,
        emergencyReleaseAuthorised: true,
        unitStatus: 'Available',
        unitGroup: 'ONegative',
      }),
    ).toEqual({ allowed: true, emergency: true, reasons: [] });
  });
});

describe('a sample’s draw time (mirrors GroupPatientRequestValidator and BloodRequest.Regroup)', () => {
  const now = Date.parse('2026-09-25T04:30:00Z');
  const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();

  it('is required, not in the future and not more than 7 days ago', () => {
    expect(sampleDrawProblem(minutesAgo(40), now)).toBeNull();
    expect(sampleDrawProblem(null, now)).toBe('Enter when the sample was drawn, as the tube or the form says.');
    expect(sampleDrawProblem(minutesAgo(-4), now)).toBeNull();
    expect(sampleDrawProblem(minutesAgo(-30), now)).toBe('The time cannot be in the future.');
    expect(sampleDrawProblem(minutesAgo(8 * 24 * 60), now)).toMatch(/more than 7 days ago is too old/);
  });

  it('refuses the first sample’s draw time for a new sample: the same draw confirms nothing', () => {
    const first = minutesAgo(40);
    expect(sampleDrawProblem(first, now, first)).toMatch(/first sample’s draw time/);
    expect(sampleDrawProblem(new Date(Date.parse(first) + 30_000).toISOString(), now, first)).toMatch(
      /first sample’s draw time/,
    );
    expect(sampleDrawProblem(minutesAgo(10), now, first)).toBeNull();
  });

  it('refuses the draw time of the sample that disagreed for the one that decides: that tube decides nothing', () => {
    const first = minutesAgo(40);
    const disagreeing = minutesAgo(20);
    expect(sampleDrawProblem(disagreeing, now, first, disagreeing)).toMatch(/draw time of the sample that disagreed/);
    expect(
      sampleDrawProblem(new Date(Date.parse(disagreeing) + 45_000).toISOString(), now, first, disagreeing),
    ).toMatch(/draw time of the sample that disagreed/);
    expect(sampleDrawProblem(minutesAgo(5), now, first, disagreeing)).toBeNull();
    expect(sampleDrawProblem(disagreeing, now, first, null)).toBeNull();
  });
});

describe('the second officer at issue (mirrors IssueSeparation)', () => {
  const checks = {
    userId: 'santosh',
    groupedByUserId: 'santosh',
    crossMatchedByUserId: 'santosh',
    crossMatched: true,
    emergency: false,
    releaseAuthorisedByUserId: null,
  };

  it('refuses red cells to the officer who both grouped the patient and cross-matched the unit', () => {
    expect(ownChecksReason(checks)).toMatch(/You grouped the patient and cross-matched this unit/);
    expect(ownChecksReason({ ...checks, userId: 'priya' })).toBeNull();
    expect(ownChecksReason({ ...checks, crossMatchedByUserId: 'priya' })).toBeNull();
    expect(ownChecksReason({ ...checks, groupedByUserId: 'priya' })).toBeNull();
  });

  it('refuses plasma to the officer who grouped the patient, and an uncross-matched unit to the doctor who released it', () => {
    const plasma = { ...checks, crossMatched: false, crossMatchedByUserId: null };
    expect(ownChecksReason(plasma)).toMatch(/issued on the group alone/);
    expect(ownChecksReason({ ...plasma, groupedByUserId: 'priya' })).toBeNull();

    const release = { ...plasma, emergency: true, releaseAuthorisedByUserId: 'dr-rao' };
    expect(ownChecksReason(release)).toBeNull();
    expect(ownChecksReason({ ...release, userId: 'dr-rao' })).toMatch(/You authorised this uncross-matched release/);
  });
});

describe('cold chain on return (mirrors ColdChain.CanRestock)', () => {
  const issued = '2026-09-26T04:00:00.000Z';
  const after = (minutes: number) => Date.parse(issued) + minutes * 60_000;

  it('restocks red cells back within 30 minutes with the temperature kept', () => {
    expect(returnOutcome('PRBC', issued, after(25), true).restock).toBe(true);
    expect(returnOutcome('PRBC', issued, after(31), true).restock).toBe(false);
    expect(returnOutcome('PRBC', issued, after(10), false).reason).toMatch(/temperature was not maintained/);
  });

  it('never restocks thawed plasma products', () => {
    expect(returnOutcome('FFP', issued, after(5), true).restock).toBe(false);
    expect(returnOutcome('Cryoprecipitate', issued, after(5), true).restock).toBe(false);
  });

  it('discards a unit that expired while out', () => {
    expect(returnOutcome('PlateletConcentrate', issued, after(20), true, '2026-09-26T04:10:00.000Z').restock).toBe(
      false,
    );
  });
});

describe('components, shelf life and screening', () => {
  const collected = '2026-09-26T02:00:00.000Z';

  it('dates expiry from collection', () => {
    expect(expiryFor('PlateletConcentrate', collected)).toBe('2026-10-01T02:00:00.000Z');
    expect(expiryFor('PRBC', collected)).toBe('2026-10-31T02:00:00.000Z');
  });

  it('validates a separation plan like the server', () => {
    const now = Date.parse(collected) + 2 * 3_600_000;
    expect(separationCheck('Triple', ['PRBC', 'FFP', 'PlateletConcentrate'], collected, now)).toBeNull();
    expect(separationCheck('Double', ['PRBC', 'FFP', 'PlateletConcentrate'], collected, now)).toMatch(/at most 2/);
    expect(separationCheck('Triple', ['FFP', 'PlateletConcentrate'], collected, now)).toMatch(/packed red cells/);
    expect(separationCheck('Single', ['PRBC'], collected, now)).toMatch(/single bag/);
    expect(separationCheck('Triple', ['WholeBlood', 'FFP'], collected, now)).toMatch(/Whole blood cannot be stored/);
    expect(separationCheck('Triple', ['PRBC', 'FFP'], collected, Date.parse(collected) + 9 * 3_600_000)).toMatch(
      /within 8 hours/,
    );
    expect(separationCheck('Triple', ['PRBC'], collected, Date.parse(collected) + 9 * 3_600_000)).toBeNull();
  });

  it('clears a unit only when all five markers are non-reactive', () => {
    const clean = {
      hiv: 'NonReactive',
      hbsAg: 'NonReactive',
      hcv: 'NonReactive',
      syphilis: 'NonReactive',
      malaria: 'NonReactive',
    } as const;
    expect(ttiState(clean)).toEqual({ complete: true, cleared: true, reactive: [], pending: [] });
    expect(ttiState({ ...clean, malaria: 'Pending' })).toMatchObject({
      complete: false,
      cleared: false,
      pending: ['malaria'],
    });
    expect(ttiState({ ...clean, hbsAg: 'Reactive' })).toMatchObject({
      complete: true,
      cleared: false,
      reactive: ['hbsAg'],
    });
  });

  it('flags expiry and low stock', () => {
    const now = Date.parse('2026-09-26T04:00:00.000Z');
    expect(expiryUrgency('2026-09-26T03:00:00.000Z', now)).toBe('expired');
    expect(expiryUrgency('2026-09-26T20:00:00.000Z', now)).toBe('today');
    expect(expiryUrgency('2026-09-28T20:00:00.000Z', now)).toBe('soon');
    expect(expiryUrgency('2026-10-26T20:00:00.000Z', now)).toBe('ok');
    expect(stockLevel('PRBC', 0)).toBe('out');
    expect(stockLevel('PRBC', 2)).toBe('low');
    expect(stockLevel('PRBC', 6)).toBe('ok');
  });
});

describe('isRequestOpen', () => {
  it('is over once every unit is issued, or the request is closed or cancelled', () => {
    expect(REQUEST_STATUSES.filter(isRequestOpen)).toEqual(['Pending', 'InProcess', 'Ready', 'PartiallyIssued']);
  });
});

describe('reactionLowers', () => {
  it('finds a lower severity and a weaker imputability than one assessed, but not a raise or a first assessment', () => {
    expect(reactionLowers('Severe', 'Probable', 'Mild', 'Unlikely')).toEqual([
      'severity Severe → Mild',
      'imputability Probable → Unlikely',
    ]);
    expect(reactionLowers('Moderate', 'NotAssessed', 'Severe', 'Excluded')).toEqual([]);
    expect(reactionLowers('Moderate', 'Possible', 'Moderate', 'Definite')).toEqual([]);
  });

  it('keeps a reaction in haemovigilance reporting until it is unlikely or excluded', () => {
    expect(haemovigilanceReportable('NotAssessed')).toBe(true);
    expect(haemovigilanceReportable('Possible')).toBe(true);
    expect(haemovigilanceReportable('Unlikely')).toBe(false);
    expect(haemovigilanceReportable('Excluded')).toBe(false);
  });
});
