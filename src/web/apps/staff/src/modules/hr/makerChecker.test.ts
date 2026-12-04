import { describe, expect, it } from 'vitest';
import { alreadyWaiting, ATTENDANCE_EXEMPTION_KIND, payRefusal } from './makerChecker';

// The refusals the HR screens explain in words (code review of 2 December 2026): one's own employee record, and a save of the
// record asking for what already waits for a second person.
describe('payRefusal', () => {
  it('explains that nobody edits their own employee record', () => {
    expect(payRefusal('hr.employee_own')).toBe(
      'This is your own employee record: someone else in HR changes it, or links your sign-in to it.',
    );
  });

  it('leaves refusals that name what to do themselves to the server message', () => {
    expect(payRefusal('payroll.not_processed')).toBeNull();
    expect(payRefusal('payroll.has_posted_inputs')).toBeNull();
    expect(payRefusal('payroll.no_bank_account')).toBeNull();
  });

  it('names the approval an exemption from attendance waits in as the server does', () => {
    expect(ATTENDANCE_EXEMPTION_KIND).toBe('hr.attendance_exempt');
  });
});

describe('alreadyWaiting', () => {
  it('names the exemption from attendance when the save asked for one', () => {
    expect(alreadyWaiting(true)).toContain('An exemption from attendance for this employee is already waiting');
  });

  it('names the payment details otherwise', () => {
    expect(alreadyWaiting(false)).toContain('A change to the payment details is already waiting');
  });
});
