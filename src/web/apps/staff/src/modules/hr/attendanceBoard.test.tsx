import type * as Core from '@hc360/core';
import { formatDateOnly, formatTime } from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { AttendanceBoardDto, AttendanceBoardRow } from './api';
import { boardCounts, boardDetail, filterBoard, liveStatusTone } from './attendance';
import { LIVE_STATUSES, liveStatusLabel } from './labels';

// The live attendance board (HR-04): what it says of each employee from the terminal punches so far, and the screen whole
// with the shell against a fake server: who to chase first, the terminals not heard from, the cards and filters, and
// the way to an employee's punches.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000b${suffix}`;
const TODAY = '2026-12-05';
const YESTERDAY = '2026-12-04';
const RADIOLOGY = id('901');

// Times are UTC; the hospital is in India (UTC+5:30). The morning shift is 07:00 to 14:00, the night 21:00 to 07:00.
const MORNING = {
  shiftCode: 'MOR',
  shiftName: 'Morning',
  shiftStart: '2026-12-05T01:30:00Z',
  shiftEnd: '2026-12-05T08:30:00Z',
};
const GENERAL = {
  shiftCode: 'GEN',
  shiftName: 'General',
  shiftStart: '2026-12-05T03:30:00Z',
  shiftEnd: '2026-12-05T12:00:00Z',
};
const LAST_NIGHT = {
  date: YESTERDAY,
  shiftCode: 'NGT',
  shiftName: 'Night',
  shiftStart: '2026-12-04T15:30:00Z',
  shiftEnd: '2026-12-05T01:30:00Z',
};

const row = (
  overrides: Partial<AttendanceBoardRow> & Pick<AttendanceBoardRow, 'employeeId' | 'employeeName' | 'status'>,
): AttendanceBoardRow => ({
  employeeCode: 'NHEMP00010',
  departmentId: null,
  departmentName: 'Nursing',
  designationName: 'Staff Nurse',
  date: TODAY,
  dayKind: 'Working',
  ...MORNING,
  isShiftDetected: false,
  firstIn: null,
  lastPunch: null,
  lastTerminal: null,
  punchCount: 0,
  lateMinutes: 0,
  earlyExitMinutes: 0,
  leaveDays: 0,
  ...overrides,
});

const ANITHA = row({
  employeeId: id('001'),
  employeeName: 'Anitha Rajan',
  employeeCode: 'NHEMP00011',
  status: 'In',
  firstIn: '2026-12-05T01:25:00Z',
  lastPunch: '2026-12-05T01:25:00Z',
  lastTerminal: 'Ward 4 terminal',
  punchCount: 1,
});
const CHITRA = row({
  employeeId: id('002'),
  employeeName: 'Chitra Devi',
  employeeCode: 'NHEMP00012',
  status: 'In',
  ...LAST_NIGHT,
  isShiftDetected: true,
  firstIn: '2026-12-04T15:22:00Z',
  lastPunch: '2026-12-04T15:22:00Z',
  lastTerminal: 'Main gate',
  punchCount: 1,
});
const DINESH = row({
  employeeId: id('003'),
  employeeName: 'Dinesh Babu',
  employeeCode: 'NHEMP00013',
  departmentName: 'Accounts',
  designationName: 'Accountant',
  status: 'Expected',
  ...GENERAL,
});
const EZHIL = row({ employeeId: id('004'), employeeName: 'Ezhil Arasi', status: 'OnLeave', leaveDays: 1 });
const FARIDA = row({ employeeId: id('005'), employeeName: 'Farida Begum', status: 'Absent', ...LAST_NIGHT });
const GOPAL = row({
  employeeId: id('006'),
  employeeName: 'Gopal Krishnan',
  status: 'Off',
  dayKind: 'WeekOff',
  shiftCode: null,
  shiftName: null,
  shiftStart: null,
  shiftEnd: null,
});
const VASANTH = row({
  employeeId: id('007'),
  employeeName: 'Vasanth Kumar',
  employeeCode: 'NHEMP00017',
  departmentId: RADIOLOGY,
  departmentName: 'Radiology',
  designationName: 'Radiographer',
  status: 'Late',
  lateMinutes: 45,
});

const ROWS = [ANITHA, CHITRA, DINESH, EZHIL, FARIDA, GOPAL, VASANTH];

const BOARD: AttendanceBoardDto = {
  asOf: '2026-12-05T02:15:00Z',
  date: TODAY,
  rows: ROWS,
  terminals: [
    {
      id: id('801'),
      name: 'Ward 4 terminal',
      location: 'Ward 4',
      connection: 'Push',
      lastHeardAt: '2026-12-05T02:14:00Z',
      isOnline: true,
    },
    {
      id: id('802'),
      name: 'Main gate',
      location: 'Main gate',
      connection: 'Pull',
      lastHeardAt: '2026-12-04T20:00:00Z',
      isOnline: false,
    },
  ],
};

describe('what the board says of each employee', () => {
  it('names every status, those to chase in red', () => {
    expect(LIVE_STATUSES.map((status) => liveStatusLabel[status])).toEqual([
      'Late, not in',
      'Absent',
      'In',
      'Expected',
      'Left',
      'On leave',
      'On duty outside',
      'No shift',
      'Off',
    ]);
    expect(liveStatusTone('Late')).toBe('danger');
    expect(liveStatusTone('Absent')).toBe('danger');
    expect(liveStatusTone('In')).toBe('success');
    expect(liveStatusTone('OnDuty')).toBe('success');
    expect(liveStatusTone('Expected')).toBe('warning');
    expect(liveStatusTone('OnLeave')).toBe('brand');
    expect(liveStatusTone('Off')).toBe('informative');
  });

  it('counts the employees at each status, none where there are none', () => {
    expect(boardCounts(ROWS)).toEqual({
      Late: 1,
      Absent: 1,
      In: 2,
      Expected: 1,
      Left: 0,
      OnLeave: 1,
      OnDuty: 0,
      NoShift: 0,
      Off: 1,
    });
  });

  it('puts the late and the absent first, then the rest by status and name', () => {
    expect(filterBoard(ROWS, undefined, '').map((r) => r.employeeName)).toEqual([
      'Vasanth Kumar',
      'Farida Begum',
      'Anitha Rajan',
      'Chitra Devi',
      'Dinesh Babu',
      'Ezhil Arasi',
      'Gopal Krishnan',
    ]);
  });

  it('keeps a status, and finds by name, employee code, department or shift', () => {
    expect(filterBoard(ROWS, 'In', '').map((r) => r.employeeName)).toEqual(['Anitha Rajan', 'Chitra Devi']);
    expect(filterBoard(ROWS, undefined, ' radiology ').map((r) => r.employeeName)).toEqual(['Vasanth Kumar']);
    expect(filterBoard(ROWS, undefined, 'nhemp00013').map((r) => r.employeeName)).toEqual(['Dinesh Babu']);
    expect(filterBoard(ROWS, undefined, 'ngt').map((r) => r.employeeName)).toEqual(['Farida Begum', 'Chitra Devi']);
    expect(filterBoard(ROWS, 'Absent', 'chitra')).toEqual([]);
  });

  it('says since when someone is in, how late, and when they came back', () => {
    expect(boardDetail(ANITHA)).toBe(`In since ${formatTime(ANITHA.firstIn)}`);
    const back = { ...ANITHA, lateMinutes: 25, punchCount: 3, lastPunch: '2026-12-05T06:00:00Z' };
    expect(boardDetail(back)).toBe(
      `In since ${formatTime(back.firstIn)} · 25 min late · back at ${formatTime(back.lastPunch)}`,
    );
    expect(boardDetail({ ...ANITHA, dayKind: 'WeekOff' })).toBe(
      `In since ${formatTime(ANITHA.firstIn)} · working on a week off`,
    );
    expect(boardDetail({ ...ANITHA, dayKind: 'Holiday' })).toBe(
      `In since ${formatTime(ANITHA.firstIn)} · working on a holiday`,
    );
  });

  it('says when someone left, and how early', () => {
    const left = {
      ...ANITHA,
      status: 'Left' as const,
      punchCount: 2,
      lastPunch: '2026-12-05T07:00:00Z',
      earlyExitMinutes: 90,
    };
    expect(boardDetail(left)).toBe(`Left at ${formatTime(left.lastPunch)} · 1 h 30 min early`);
  });

  it('says when the shift began or begins for those not in, and why the others are away', () => {
    expect(boardDetail(VASANTH)).toBe(`Shift began at ${formatTime(VASANTH.shiftStart)}, 45 min ago`);
    expect(boardDetail(DINESH)).toBe(`Due at ${formatTime(DINESH.shiftStart)}`);
    expect(boardDetail(FARIDA)).toBe(`No punch in the shift (ended ${formatTime(FARIDA.shiftEnd)})`);
    expect(boardDetail(EZHIL)).toBe('Approved leave');
    expect(boardDetail({ ...EZHIL, leaveDays: 0.5 })).toBe('Half a day of leave');
    expect(boardDetail({ ...EZHIL, status: 'OnDuty', leaveDays: 0 })).toBe('Approved duty away from the hospital');
    expect(boardDetail(GOPAL)).toBe('Week off');
    expect(boardDetail({ ...GOPAL, dayKind: 'Holiday' })).toBe('Holiday');
    expect(boardDetail({ ...GOPAL, status: 'NoShift', dayKind: 'Working' })).toBe(
      'No shift planned: no roster entry, usual shift or punch',
    );
  });
});

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  server = fakeServer({
    'GET /api/v1/settings/public': {},
    'GET /api/v1/hr/attendance/today': BOARD,
    'GET /api/v1/masters/lookups/departments': [{ id: RADIOLOGY, code: 'RAD', name: 'Radiology' }],
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** The board's rows on the screen, header left out, as their text. */
const shownRows = (table: HTMLElement) =>
  within(table)
    .getAllByRole('row')
    .slice(1)
    .map((tr) => tr.textContent ?? '');

const rowOf = (table: HTMLElement, name: string) => within(table).getByText(name).closest('tr') as HTMLElement;

describe('attendance today screen', SCREEN_TESTS, () => {
  it('shows where everyone stands, those to chase at the top, and the terminals not heard from', async () => {
    openScreen('/hr/attendance/today');
    const table = await screen.findByRole('table', { name: 'Attendance today' }, SLOW);
    await within(table).findByText('Vasanth Kumar', {}, SLOW);

    const order = shownRows(table).map((text) => ROWS.find((r) => text.includes(r.employeeName))?.employeeName);
    expect(order).toEqual([
      'Vasanth Kumar',
      'Farida Begum',
      'Anitha Rajan',
      'Chitra Devi',
      'Dinesh Babu',
      'Ezhil Arasi',
      'Gopal Krishnan',
    ]);
    expect(within(rowOf(table, 'Vasanth Kumar')).getByText('Late, not in')).toBeInTheDocument();
    expect(within(rowOf(table, 'Anitha Rajan')).getByText('Ward 4 terminal')).toBeInTheDocument();

    // A night nurse still on last night's shift: the shift's date is shown, and that it was read from her punch.
    const chitra = rowOf(table, 'Chitra Devi');
    expect(within(chitra).getByText('from punches')).toBeInTheDocument();
    expect(chitra.textContent).toContain(`from ${formatDateOnly(YESTERDAY)}`);
    expect(rowOf(table, 'Anitha Rajan').textContent).not.toContain(`from ${formatDateOnly(TODAY)}`);

    expect(screen.getByText('A terminal is not heard from')).toBeInTheDocument();
    expect(screen.getByText(/Main gate \(since/)).toBeInTheDocument();
    expect(screen.queryByText(/Ward 4 terminal \(since/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Check the terminals' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Today', selected: true })).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('shows only the late when their card is clicked, and everyone again on a second click', async () => {
    const user = userEvent.setup();
    openScreen('/hr/attendance/today');
    const table = await screen.findByRole('table', { name: 'Attendance today' }, SLOW);
    await within(table).findByText('Vasanth Kumar', {}, SLOW);

    await user.click(screen.getByRole('button', { name: /^Late, not in/ }));
    await waitFor(() => expect(shownRows(table)).toHaveLength(1), SLOW);
    expect(shownRows(table)[0]).toContain('Vasanth Kumar');
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('Late');

    await user.click(screen.getByRole('button', { name: /^Late, not in/ }));
    await waitFor(() => expect(shownRows(table)).toHaveLength(ROWS.length), SLOW);
  });

  it('finds an employee by department and opens the punches of the shift shown', async () => {
    const user = userEvent.setup();
    const { router } = openScreen('/hr/attendance/today');
    const table = await screen.findByRole('table', { name: 'Attendance today' }, SLOW);
    await within(table).findByText('Vasanth Kumar', {}, SLOW);

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'accounts');
    await waitFor(() => expect(shownRows(table)).toHaveLength(1), SLOW);
    expect(shownRows(table)[0]).toContain('Dinesh Babu');

    await user.clear(screen.getByRole('searchbox', { name: 'Search' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'chitra');
    // The search is deferred: the last one's single row may still be shown for a moment.
    await waitFor(() => expect(shownRows(table)).toEqual([expect.stringContaining('Chitra Devi')]), SLOW);
    await user.click(within(table).getByText('Chitra Devi'));
    await waitFor(() => expect(router.state.location.pathname).toBe('/hr/attendance/punches'), SLOW);
    // Her night began yesterday, so her punches from then to today.
    expect(router.state.location.search).toMatchObject({ employeeId: CHITRA.employeeId, from: YESTERDAY, to: TODAY });
  });

  it('asks the server for one department when it is chosen', async () => {
    const user = userEvent.setup();
    openScreen('/hr/attendance/today');
    await screen.findByRole('table', { name: 'Attendance today' }, SLOW);
    const department = screen.getByRole('combobox', { name: 'Department' });
    await waitFor(
      () => expect(within(department).getByRole('option', { name: 'Radiology' })).toBeInTheDocument(),
      SLOW,
    );

    await user.selectOptions(department, 'Radiology');
    await waitFor(
      () =>
        expect(
          server.requests
            .filter((request) => request.path === '/api/v1/hr/attendance/today')
            .at(-1)
            ?.url.searchParams.get('departmentId'),
        ).toBe(RADIOLOGY),
      SLOW,
    );
  });
});
