import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import type { BiometricDeviceDto, TerminalUsersResult } from './api';

// One attendance terminal (INT-BIO), the screen whole with the shell against a fake server: what the terminal holds and
// the warning when its memory is nearly full, the people enrolled on it with where each stands, the staff who cannot
// punch there, a read that fails, and the way there from the terminals screen.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000c${suffix}`;
const WARD4 = id('401');
const GATE = id('402');
const USERS = `/api/v1/hr/biometric-devices/${WARD4}/users`;

const terminal = (
  overrides: Partial<BiometricDeviceDto> & Pick<BiometricDeviceDto, 'id' | 'name'>,
): BiometricDeviceDto => ({
  serialNumber: 'CKJV215060387',
  location: 'Ward 4, nurses’ station',
  departmentId: null,
  model: null,
  allowedIpAddress: null,
  hasApiKey: false,
  isActive: true,
  lastPushAt: null,
  lastHandshakeAt: '2026-12-05T04:20:00Z',
  lastIpAddress: '192.168.1.201',
  isOnline: true,
  version: 3,
  connection: 'Pull',
  pullAddress: '192.168.1.201',
  pullPort: 4370,
  pullEveryMinutes: 10,
  lastPullAt: '2026-12-05T04:20:00Z',
  lastPullError: null,
  clockOffsetSeconds: 4,
  offlineSince: null,
  firmware: 'Ver 6.60 Apr 28 2017',
  reportedModel: 'SpeedFace-V5L',
  userCount: 4,
  userCapacity: 3000,
  fingerprintCount: 7,
  fingerprintCapacity: 6000,
  faceCount: null,
  faceCapacity: null,
  recordCount: 92_000,
  recordCapacity: 100_000,
  infoReadAt: '2026-12-05T04:20:00Z',
  ...overrides,
});

const DEVICES = [
  terminal({ id: WARD4, name: 'Ward 4 terminal' }),
  terminal({
    id: GATE,
    name: 'Main gate',
    serialNumber: 'CQZ7232460117',
    connection: 'Push',
    pullAddress: null,
    firmware: null,
    reportedModel: null,
    userCount: null,
    userCapacity: null,
    fingerprintCount: null,
    fingerprintCapacity: null,
    recordCount: null,
    recordCapacity: null,
    infoReadAt: null,
  }),
];

const ROLL: TerminalUsersResult = {
  success: true,
  error: null,
  readAt: '2026-12-05T04:25:00Z',
  users: [
    {
      pin: '9',
      name: 'ANITHA',
      isAdministrator: true,
      isDisabled: false,
      employeeId: id('e01'),
      employeeCode: 'NH0009',
      employeeName: 'Anitha Rajan',
      employeeStatus: 'Active',
      leavingDate: null,
      unmatchedPunches: 0,
    },
    {
      pin: '10',
      name: 'BALA',
      isAdministrator: false,
      isDisabled: false,
      employeeId: id('e02'),
      employeeCode: 'NH0010',
      employeeName: 'Bala Murugan',
      employeeStatus: 'Separated',
      leavingDate: '2026-11-30',
      unmatchedPunches: 0,
    },
    {
      pin: '11',
      name: 'CHITRA',
      isAdministrator: false,
      isDisabled: true,
      employeeId: id('e03'),
      employeeCode: 'NH0011',
      employeeName: 'Chitra Devi',
      employeeStatus: 'Probation',
      leavingDate: null,
      unmatchedPunches: 0,
    },
    {
      pin: '101',
      name: 'TEMP DRIVER',
      isAdministrator: false,
      isDisabled: false,
      employeeId: null,
      employeeCode: null,
      employeeName: null,
      employeeStatus: null,
      leavingDate: null,
      unmatchedPunches: 3,
    },
  ],
  notEnrolled: [
    { employeeId: id('e04'), employeeCode: 'NH0012', employeeName: 'Dinesh Babu', pin: '1042' },
    { employeeId: id('e05'), employeeCode: 'NH0013', employeeName: 'Ezhil Arasi', pin: null },
  ],
};

let server: ReturnType<typeof fakeServer>;
let rollAnswer: (request: FakeRequest) => unknown;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  rollAnswer = () => ROLL;
  server = fakeServer({
    'GET /api/v1/settings/public': {},
    'GET /api/v1/hr/biometric-devices': DEVICES,
    'GET /api/v1/hr/biometric-devices/reading': { provider: 'zkteco', problem: null },
    [`GET ${USERS}`]: (request: FakeRequest) => rollAnswer(request),
    'GET /api/v1/masters/lookups/departments': [],
    'GET /api/v1/hr/employees': { items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0 },
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const reads = () => server.requests.filter((r) => r.method === 'GET' && r.path === USERS).length;

/** A table's rows on the screen, header left out, as their text. */
const shownRows = (table: HTMLElement) =>
  within(table)
    .getAllByRole('row')
    .slice(1)
    .map((tr) => tr.textContent ?? '');

const rowOf = (table: HTMLElement, text: string) => within(table).getByText(text).closest('tr') as HTMLElement;

describe('attendance terminal screen', SCREEN_TESTS, () => {
  it('shows what the terminal holds, warns that its memory is nearly full, and who is on it', async () => {
    openScreen(`/hr/devices/${WARD4}`);
    const table = await screen.findByRole('table', { name: 'People on the terminal' }, SLOW);
    await within(table).findByText('Anitha Rajan', {}, SLOW);

    expect(screen.getByText('Memory for punches 92% full')).toBeInTheDocument();
    expect(screen.getByText('92,000 of 1,00,000 (92%)')).toBeInTheDocument();
    expect(screen.getByText('4 of 3,000 (0%)')).toBeInTheDocument();
    expect(screen.getByText('SpeedFace-V5L · firmware Ver 6.60 Apr 28 2017')).toBeInTheDocument();

    expect(shownRows(table)).toHaveLength(4);
    expect(within(rowOf(table, 'ANITHA')).getByText('Administrator of the terminal')).toBeInTheDocument();
    expect(within(rowOf(table, 'BALA')).getByText('Left')).toBeInTheDocument();
    expect(rowOf(table, 'BALA').textContent).toContain('remove them from the terminal');
    expect(within(rowOf(table, 'CHITRA')).getByText('Switched off')).toBeInTheDocument();
    expect(within(rowOf(table, 'CHITRA')).getByText('On probation')).toBeInTheDocument();
    const unknown = rowOf(table, 'TEMP DRIVER');
    expect(within(unknown).getByText('No employee has this number; 3 punches wait for one.')).toBeInTheDocument();
    expect(within(unknown).getByRole('button', { name: 'Assign to employee' })).toBeInTheDocument();
    expect(within(rowOf(table, 'ANITHA')).queryByRole('button', { name: 'Assign to employee' })).toBeNull();
    expect(within(table).getByRole('link', { name: 'Anitha Rajan' })).toHaveAttribute(
      'href',
      `/hr/employees/${id('e01')}`,
    );

    const missing = screen.getByRole('table', { name: 'Staff not on the terminal' });
    expect(within(rowOf(missing, 'Dinesh Babu')).getByText('Enrol them on the terminal as 1042.')).toBeInTheDocument();
    expect(within(rowOf(missing, 'Ezhil Arasi')).getByText('None yet')).toBeInTheDocument();

    // The terminal is read once, when the screen opens.
    expect(reads()).toBe(1);
    await expectNoAxeViolations();
  });

  it('shows only the numbers no employee has, and gives one to an employee', async () => {
    const user = userEvent.setup();
    openScreen(`/hr/devices/${WARD4}`);
    const table = await screen.findByRole('table', { name: 'People on the terminal' }, SLOW);
    await within(table).findByText('Anitha Rajan', {}, SLOW);

    await user.click(screen.getByRole('button', { name: /^Not linked/ }));
    await waitFor(() => expect(shownRows(table)).toHaveLength(1), SLOW);
    expect(shownRows(table)[0]).toContain('TEMP DRIVER');
    expect(screen.getByRole('combobox', { name: 'Show' })).toHaveValue('unlinked');

    await user.click(within(table).getByRole('button', { name: 'Assign to employee' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign PIN 101' }, SLOW);
    expect(dialog.textContent).toContain('On the terminal as TEMP DRIVER.');
    expect(dialog.textContent).toContain('Their 3 earlier punch(es) are linked to them.');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull(), SLOW);

    // The page is hidden from assistive technology while the dialog is open, and shown again once it has gone.
    await user.click(await screen.findByRole('button', { name: /^Not linked/ }, SLOW));
    await waitFor(() => expect(shownRows(table)).toHaveLength(4), SLOW);
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'NH0010');
    await waitFor(() => expect(shownRows(table)).toHaveLength(1), SLOW);
    expect(shownRows(table)[0]).toContain('Bala Murugan');
  });

  it('says why the terminal could not be read, and reads it again when asked', async () => {
    const user = userEvent.setup();
    rollAnswer = () => ({
      success: false,
      error: 'The terminal did not answer at 192.168.1.201:4370.',
      readAt: '2026-12-05T04:25:00Z',
      users: [],
      notEnrolled: [],
    });
    openScreen(`/hr/devices/${WARD4}`);
    expect(await screen.findByText('The terminal could not be read', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('The terminal did not answer at 192.168.1.201:4370.')).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Staff not on the terminal' })).toBeNull();

    rollAnswer = () => ROLL;
    await user.click(screen.getByRole('button', { name: 'Read again' }));
    const table = screen.getByRole('table', { name: 'People on the terminal' });
    await within(table).findByText('Anitha Rajan', {}, SLOW);
    expect(screen.queryByText('The terminal could not be read')).toBeNull();
    expect(reads()).toBe(2);
  });

  it('does not connect to a terminal that sends its punches', async () => {
    openScreen(`/hr/devices/${GATE}`);
    expect(await screen.findByText(/This terminal sends its punches/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Main gate' })).toBeInTheDocument();
    expect(reads()).toBe(0);
  });

  it('points out a nearly full terminal on the terminals screen and opens it from its menu', async () => {
    const user = userEvent.setup();
    const { router } = openScreen('/hr/devices');
    const table = await screen.findByRole('table', { name: 'Attendance terminals' }, SLOW);
    await within(table).findByText('Ward 4 terminal', {}, SLOW);
    expect(within(rowOf(table, 'Ward 4 terminal')).getByText('Memory for punches 92% full')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Actions for Ward 4 terminal' }));
    await user.click(await screen.findByRole('menuitem', { name: 'People and memory' }));
    await waitFor(() => expect(router.state.location.pathname).toBe(`/hr/devices/${WARD4}`), SLOW);
    expect(await screen.findByRole('table', { name: 'People on the terminal' }, SLOW)).toBeInTheDocument();
  });
});
