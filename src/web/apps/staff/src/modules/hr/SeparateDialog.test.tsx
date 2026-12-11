import type * as Core from '@hc360/core';
import { todayIso, useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, json, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { EmployeeDetail } from './api';
import { SeparateDialog } from './SeparateDialog';

// Separation records an exit that has happened: the last working day is limited to today (the hospital's) and the
// joining date, in the date field and again when the form is sent.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const EMPLOYEE_ID = '0192a000-0000-7000-8000-00000000c201';
const EMPLOYEE = {
  id: EMPLOYEE_ID,
  fullName: 'Revathi Sundaram',
  joiningDate: '2020-04-01',
  version: 7,
} as EmployeeDetail;

const HR: AuthUser = { ...STAFF_USER, roles: ['HrManager'], permissions: ['hr.employees.manage'] };

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show() {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: HR,
    locked: false,
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Hc360ThemeProvider>
        <SeparateDialog open onClose={() => undefined} employee={EMPLOYEE} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

const nextDay = (iso: string) => {
  const day = new Date(`${iso}T00:00:00Z`);
  day.setUTCDate(day.getUTCDate() + 1);
  return day.toISOString().slice(0, 10);
};

describe('separation dialog', SCREEN_TESTS, () => {
  it('limits the last working day to the joining date and today', async () => {
    show();

    const dialog = await screen.findByRole('alertdialog', {}, SLOW);
    const day = within(dialog).getByLabelText(/Last working day/);
    expect(day).toHaveAttribute('min', '2020-04-01');
    expect(day).toHaveAttribute('max', todayIso());
    expect(day).toHaveValue(todayIso());
  });

  it('does not send a last working day still to come, and sends today', async () => {
    const server = fakeServer({ [`POST /api/v1/hr/employees/${EMPLOYEE_ID}/separate`]: json({ warnings: [] }) });
    const user = userEvent.setup();
    show();

    const dialog = await screen.findByRole('alertdialog', {}, SLOW);
    const day = within(dialog).getByLabelText(/Last working day/);
    fireEvent.change(day, { target: { value: nextDay(todayIso()) } });
    await user.click(within(dialog).getByRole('button', { name: 'Separate employee' }));

    expect(await within(dialog).findByText(/still to come/)).toBeInTheDocument();
    expect(server.requests.filter((r) => r.method === 'POST')).toHaveLength(0);

    fireEvent.change(day, { target: { value: todayIso() } });
    await user.click(within(dialog).getByRole('button', { name: 'Separate employee' }));
    await waitFor(() => expect(notify.success).toHaveBeenCalled());
    expect(server.requests.filter((r) => r.method === 'POST').at(-1)?.body).toMatchObject({
      lastWorkingDay: todayIso(),
      version: 7,
    });
  });
});
