import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as HR_ANSWERS } from '@/test/roleAccess/hr';
import { RECORD_ID } from '@/test/roleAccessIds';
import type { LeaveRequestDto } from './api';

// HR staff take leave too (Nana Hospitals, 18 December 2026: the HR sign-in had no way to apply for its own). The HR
// leave screens offer "Apply for my leave", which opens My HR's form, and the signed-in person's own request shows no
// decision buttons there: someone else decides it. Signed in here as Dr. Meera Iyer (the fixtures' My HR profile), who
// decides leave and has a request of her own waiting beside Lalitha Menon's.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

// The fixtures' ids: Dr. Meera Iyer's employee record and casual leave.
const MEERA = '0192a000-0000-7000-8000-0000000079e2';

const request = (overrides: Partial<LeaveRequestDto> & Pick<LeaveRequestDto, 'id'>): LeaveRequestDto => ({
  status: 'Pending',
  employeeId: RECORD_ID,
  employeeCode: 'NH0412',
  employeeName: 'Lalitha Menon',
  leaveTypeId: '0192a000-0000-7000-8000-000000007935',
  leaveTypeCode: 'CL',
  fromDate: '2026-12-28',
  fromSession: 'FirstHalf',
  toDate: '2026-12-29',
  toSession: 'SecondHalf',
  days: 2,
  reason: 'Family function in Thrissur',
  appliedAt: '2026-12-18T04:00:00Z',
  decidedAt: null,
  decisionNote: null,
  attachmentFileId: null,
  ...overrides,
});

const WAITING = [
  request({ id: '0192a000-0000-7000-8000-0000000007a1' }),
  request({
    id: '0192a000-0000-7000-8000-0000000007a2',
    employeeId: MEERA,
    employeeCode: 'NH0108',
    employeeName: 'Dr. Meera Iyer',
    reason: 'Daughter’s school day',
  }),
];

/** The server's answer to a sign-in with no employee record linked. */
const notLinked = () =>
  new Response(JSON.stringify({ title: 'Not linked', status: 404, code: 'hr.self.not_linked' }), {
    status: 404,
    headers: { 'content-type': 'application/problem+json' },
  });

beforeEach(() => {
  stubBrowserApis();
  fakeServer({
    ...HR_ANSWERS,
    'GET /api/v1/hr/leave/requests': paged(WAITING),
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('HR applying for their own leave', SCREEN_TESTS, () => {
  it('shows no decision buttons on their own request in the leave requests', async () => {
    openScreen('/hr/leave');

    const table = await screen.findByRole('table', { name: 'Leave requests' }, SLOW);
    await within(table).findByText('Dr. Meera Iyer', {}, SLOW);
    expect(await within(table).findByRole('button', { name: /^Approve Lalitha Menon/ }, SLOW)).toBeInTheDocument();
    expect(within(table).queryByRole('button', { name: /^Approve Dr\. Meera Iyer/ })).toBeNull();
    expect(within(table).queryByRole('button', { name: /^Reject Dr\. Meera Iyer/ })).toBeNull();
    expect(within(table).getByText('Your own leave: someone else decides it')).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('opens My HR’s leave form from the leave requests', async () => {
    const user = userEvent.setup();
    const { router } = openScreen('/hr/leave');

    await user.click(await screen.findByRole('button', { name: 'Apply for my leave' }, SLOW));
    expect(await screen.findByRole('heading', { level: 1, name: 'Apply for leave' }, SLOW)).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/hr/me/apply-leave');
  });

  it('keeps "Apply for an employee" beside it', async () => {
    openScreen('/hr/leave');

    expect(await screen.findByRole('button', { name: 'Apply for my leave' }, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Apply for an employee' })).toBeInTheDocument();
  });

  it('shows no decision buttons on their own request in the HR overview, and offers the form there too', async () => {
    openScreen('/hr');

    const table = await screen.findByRole('table', { name: 'Leave waiting for approval' }, SLOW);
    await within(table).findByText('Dr. Meera Iyer', {}, SLOW);
    expect(await within(table).findByRole('button', { name: /^Approve Lalitha Menon/ }, SLOW)).toBeInTheDocument();
    expect(within(table).queryByRole('button', { name: /^Approve Dr\. Meera Iyer/ })).toBeNull();
    expect(within(table).getByText('Your own leave: someone else decides it')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Apply for my leave' })).toBeInTheDocument();
  });

  it('says who links the sign-in when it is not linked to an employee record', async () => {
    fakeServer({
      ...HR_ANSWERS,
      'GET /api/v1/hr/me/profile': notLinked(),
    });
    openScreen('/hr/me/apply-leave');

    expect(await screen.findByText('Your sign-in is not linked to an employee record', {}, SLOW)).toBeInTheDocument();
    expect(
      screen.getByText(/Someone else in HR, or the hospital administrator, links your HealthCare360 sign-in/),
    ).toBeInTheDocument();
  });
});
