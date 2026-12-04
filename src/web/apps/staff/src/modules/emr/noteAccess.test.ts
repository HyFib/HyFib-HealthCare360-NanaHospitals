import { describe, expect, it } from 'vitest';
import { booksFollowUp, followUpPassed, followUpSignLine, noteAccess } from './noteAccess';

describe('who writes and signs an open note', () => {
  it('lets its author or a covering doctor write and sign it', () => {
    expect(noteAccess({ status: 'InProgress', mayWrite: true, maySign: true })).toBe('write');
  });

  it('lets an account that writes for its doctor write it, and its doctor sign it', () => {
    expect(noteAccess({ status: 'InProgress', mayWrite: true, maySign: false })).toBe('scribe');
  });

  it('shows another doctor the note to read', () => {
    expect(noteAccess({ status: 'InProgress', mayWrite: false, maySign: false })).toBe('readOnly');
  });

  it('leaves a signed note to the amendment, and an older server to write it as before', () => {
    expect(noteAccess({ status: 'Signed', mayWrite: false, maySign: false })).toBe('write');
    expect(noteAccess({ status: 'InProgress' })).toBe('write');
  });
});

describe('the follow-up date when the note is signed', () => {
  const today = '2026-10-20';

  it('has passed when it is before the day of signing', () => {
    expect(followUpPassed('2026-10-19', today)).toBe(true);
    expect(followUpPassed('2026-10-20', today)).toBe(false);
    expect(followUpPassed(null, today)).toBe(false);
  });

  it('books a follow-up only for a later day, and says so in the sign dialog', () => {
    expect(followUpSignLine('2026-10-27', today)).toEqual({ ok: true, text: expect.stringMatching(/^Follow-up on /) });
    expect(followUpSignLine(null, today)).toEqual({ ok: true, text: 'No follow-up date' });

    const passed = followUpSignLine('2026-10-03', today);
    expect(passed.ok).toBe(false);
    expect(passed.text).toContain('has passed');
    const sameDay = followUpSignLine(today, today);
    expect(sameDay.ok).toBe(false);
    expect(sameDay.text).toContain('no follow-up visit is booked');
  });

  it('is not checked for a note of a stay or an in-patient note, which books no follow-up', () => {
    expect(booksFollowUp({ admissionId: null, type: 'OutPatient' })).toBe(true);
    expect(booksFollowUp({ admissionId: 'a1', type: 'OutPatient' })).toBe(false);
    expect(booksFollowUp({ admissionId: null, type: 'InPatient' })).toBe(false);
    expect(followUpSignLine('2026-10-03', today, false)).toEqual({
      ok: true,
      text: expect.stringMatching(/^Follow-up on /),
    });
  });
});
