import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as HR_ANSWERS } from '@/test/roleAccess/hr';
import { RECORD_ID } from '@/test/roleAccessIds';

// One employee's record (Staff Nurse Lalitha Menon) shows its parts as boxes, like the home screen's quick actions,
// as Nana Hospitals asked on 18 December 2026: the open part is marked, a box opens its part below the boxes, and the
// boxes for attendance and pay show only to staff who may see them.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const PARTS = 'Parts of the employee record';

beforeEach(() => {
  stubBrowserApis();
  fakeServer(HR_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the parts of an employee record as boxes', SCREEN_TESTS, () => {
  it('opens on the details, and a box opens its part', async () => {
    const user = userEvent.setup();
    const { router } = openScreen(`/hr/employees/${RECORD_ID}`);

    const parts = await screen.findByRole('navigation', { name: PARTS }, SLOW);
    const boxes = within(parts).getAllByRole('button');
    expect(boxes.map((b) => b.textContent)).toEqual([
      'DetailsPersonal, contact and job details',
      'Pay and statutoryBank account, PAN, PF and ESI',
      'CredentialsLicences and registrations',
      'LeaveBalances and leave requests',
      'AttendanceDays present and punches',
      'SalarySalary structure and revisions',
      'PayslipsMonthly payslips',
    ]);
    expect(within(parts).getByRole('button', { name: /^Details/ })).toHaveAttribute('aria-current', 'true');
    expect(screen.getByRole('heading', { level: 2, name: 'Details' })).toBeInTheDocument();
    // No tabs any more: the boxes take their place.
    expect(screen.queryByRole('tablist')).toBeNull();
    await expectNoAxeViolations();

    await user.click(within(parts).getByRole('button', { name: /^Leave/ }));
    await waitFor(() =>
      expect(within(parts).getByRole('button', { name: /^Leave/ })).toHaveAttribute('aria-current', 'true'),
    );
    expect(within(parts).getByRole('button', { name: /^Details/ })).not.toHaveAttribute('aria-current');
    expect(screen.getByRole('heading', { level: 2, name: 'Leave' })).toBeInTheDocument();
    // The open part stays in the address, so a link or a reload opens it again.
    expect(router.state.location.search).toEqual({ tab: 'leave' });
  });

  it('opens the part that the address names', async () => {
    openScreen(`/hr/employees/${RECORD_ID}?tab=credentials`);

    const parts = await screen.findByRole('navigation', { name: PARTS }, SLOW);
    expect(within(parts).getByRole('button', { name: /^Credentials/ })).toHaveAttribute('aria-current', 'true');
    expect(screen.getByRole('heading', { level: 2, name: 'Credentials' })).toBeInTheDocument();
  });

  it('shows no attendance or pay boxes to staff who may not see them', async () => {
    const records = { ...STAFF_USER, roles: ['FrontOffice'], permissions: ['hr.employees.read'] };
    openScreen(`/hr/employees/${RECORD_ID}`, records);

    const parts = await screen.findByRole('navigation', { name: PARTS }, SLOW);
    const names = within(parts)
      .getAllByRole('button')
      .map((b) => b.textContent);
    expect(names.some((n) => n?.startsWith('Attendance'))).toBe(false);
    expect(names.some((n) => n?.startsWith('Salary'))).toBe(false);
    expect(names.some((n) => n?.startsWith('Payslips'))).toBe(false);
  });
});
