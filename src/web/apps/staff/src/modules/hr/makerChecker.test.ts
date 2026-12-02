import { describe, expect, it } from 'vitest';
import { ATTENDANCE_EXEMPTION_KIND, payRefusal } from './makerChecker';

// The refusals the HR screens explain in words (code review of 2 December 2026): one's own employee record, a payroll
// holding what another module posted, and a payee paid by bank transfer with no account in force.
describe('payRefusal', () => {
  it('explains that nobody edits their own employee record', () => {
    expect(payRefusal('hr.employee_own')).toBe(
      'This is your own employee record: someone else in HR changes it, or links your sign-in to it.',
    );
  });

  it('explains why a payroll holding what another module posted is processed again, not deleted', () => {
    expect(payRefusal('payroll.has_posted_inputs')).toContain('Process it again instead of deleting it.');
  });

  it('explains what to do about a bank transfer with no account in force', () => {
    expect(payRefusal('payroll.no_bank_account')).toContain('Approve the account waiting for approval');
  });

  it('leaves other refusals to the server message', () => {
    expect(payRefusal('payroll.not_processed')).toBeNull();
  });

  it('names the approval an exemption from attendance waits in as the server does', () => {
    expect(ATTENDANCE_EXEMPTION_KIND).toBe('hr.attendance_exempt');
  });
});
