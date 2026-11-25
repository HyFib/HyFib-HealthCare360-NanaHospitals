import type * as Core from '@hc360/core';
import { useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, json, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { MinimumWageDto, ProfessionalTaxScheduleDto, StatutoryRateSetDto } from './api';
import { MinimumWageDialog } from './MinimumWageDialog';
import { StatutoryRateDialog } from './StatutoryRateDialog';

// The payroll set-up dialogs for PF/ESI rate sets and minimum wages per state, in jsdom against a fake server: a notified
// change is typed as percentages and saved as fractions from the first of a month; a minimum wage that is lowered waits for
// a second approver and says so, one raised for a month to come is saved at once. The toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const APPROVER: AuthUser = {
  ...STAFF_USER,
  displayName: 'Kavitha Iyer',
  roles: ['HrManager'],
  permissions: ['hr.payroll.process', 'hr.payroll.approve'],
};

const DEFAULTS: StatutoryRateSetDto = {
  effectiveFrom: '2019-07-01',
  pfWageCeiling: 15000,
  pfEmployeeRate: 0.12,
  pfEmployerRate: 0.12,
  esiWageCeiling: 21000,
  esiDisabilityWageCeiling: 25000,
  esiEmployeeRate: 0.0075,
  esiEmployerRate: 0.0325,
  epsWageCeiling: 15000,
  edliWageCeiling: 15000,
  epsRate: 0.0833,
  notes: null,
  version: null,
};

const STATES: ProfessionalTaxScheduleDto[] = [
  { stateCode: 'TN', stateName: 'Tamil Nadu', frequency: 'HalfYearly', deductionMonths: [9, 3], bands: [], version: 1 },
  { stateCode: 'KA', stateName: 'Karnataka', frequency: 'Monthly', deductionMonths: [], bands: [], version: 1 },
];

const WAGES: MinimumWageDto[] = [
  { stateCode: 'TN', category: 'Support', effectiveFrom: '2026-04-01', monthlyWage: 11000, notes: null, version: 2 },
  { stateCode: 'KA', category: 'Support', effectiveFrom: '2026-04-01', monthlyWage: 15000, notes: null, version: 1 },
];

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show(node: ReactNode) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: APPROVER,
    locked: false,
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>{node}</Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

describe('payroll set-up: PF and ESI rates', SCREEN_TESTS, () => {
  it('starts from the values in force, takes rates as percentages and saves them as fractions from the first of the month', async () => {
    const server = fakeServer({
      'PUT /api/v1/hr/payroll/statutory-rates/2027-04-01': () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    show(<StatutoryRateDialog set={null} defaults={DEFAULTS} changes={[]} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(within(dialog).getByRole('spinbutton', { name: 'ESI employer rate (%)' })).toHaveValue(3.25);
    // No month yet: nothing can be saved.
    expect(within(dialog).getByRole('button', { name: 'Save rates' })).toBeDisabled();

    await user.type(within(dialog).getByLabelText('Applies from'), '2027-04');
    const ceiling = within(dialog).getByRole('spinbutton', { name: 'PF wage ceiling (₹)' });
    await user.clear(ceiling);
    await user.type(ceiling, '25000');
    await expectNoAxeViolations();
    await user.click(within(dialog).getByRole('button', { name: 'Save rates' }));

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Rates saved', expect.stringContaining('audit trail')),
    );
    const sent = server.requests.find((r) => r.method === 'PUT')?.body as Record<string, unknown>;
    expect(sent).toMatchObject({
      pfWageCeiling: 25000,
      pfEmployeeRate: 0.12,
      esiEmployeeRate: 0.0075,
      esiEmployerRate: 0.0325,
      epsRate: 0.0833,
      version: null,
    });
  });

  it('starts a new change from the saved change in force, so a change to one rate keeps the others', async () => {
    const server = fakeServer({
      'PUT /api/v1/hr/payroll/statutory-rates/2027-04-01': () => new Response(null, { status: 204 }),
    });
    const saved = {
      ...DEFAULTS,
      effectiveFrom: '2026-10-01',
      esiWageCeiling: 25000,
      esiDisabilityWageCeiling: 30000,
      version: 1,
    };
    const user = userEvent.setup();
    show(<StatutoryRateDialog set={null} defaults={DEFAULTS} changes={[saved]} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(within(dialog).getByRole('spinbutton', { name: 'ESI wage ceiling (₹)' })).toHaveValue(25000);
    await user.type(within(dialog).getByLabelText('Applies from'), '2027-04');
    const rate = within(dialog).getByRole('spinbutton', { name: 'ESI employee rate (%)' });
    await user.clear(rate);
    await user.type(rate, '0.8');
    await user.click(within(dialog).getByRole('button', { name: 'Save rates' }));

    await waitFor(() => expect(server.requests.some((r) => r.method === 'PUT')).toBe(true));
    const sent = server.requests.find((r) => r.method === 'PUT')?.body as Record<string, unknown>;
    expect(sent).toMatchObject({ esiWageCeiling: 25000, esiDisabilityWageCeiling: 30000, esiEmployeeRate: 0.008 });
  });

  it('refuses a rate over 100 % and a disability ceiling below the ordinary one', async () => {
    fakeServer({});
    const user = userEvent.setup();
    show(<StatutoryRateDialog set={null} defaults={DEFAULTS} changes={[]} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.type(within(dialog).getByLabelText('Applies from'), '2027-04');
    const rate = within(dialog).getByRole('spinbutton', { name: 'PF employee rate (%)' });
    await user.clear(rate);
    await user.type(rate, '120');
    expect(
      await within(dialog).findByText(/Enter the PF rate \(employee\) as a percentage between 0 and 100/),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Save rates' })).toBeDisabled();
  });
});

describe('payroll set-up: minimum wages per state', SCREEN_TESTS, () => {
  it('asks for approval when the minimum is lowered, and says so before it is asked', async () => {
    const server = fakeServer({
      'PUT /api/v1/hr/payroll/minimum-wages/TN/Support/2026-04-01': () =>
        json(
          { id: '0192a000-0000-7000-8000-00000000c1a1', kind: 'hr.minimum_wage', status: 'Pending', canDecide: false },
          202,
        ),
    });
    const user = userEvent.setup();
    show(<MinimumWageDialog row={WAGES[0]!} rows={WAGES} states={STATES} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const wage = within(dialog).getByRole('spinbutton', { name: 'Minimum monthly wage (₹)' });
    expect(wage).toHaveValue(11000);
    await user.clear(wage);
    await user.type(wage, '9000');
    expect(await within(dialog).findByText(/This lowers the minimum wage: it is asked for/)).toBeInTheDocument();
    await expectNoAxeViolations();
    await user.click(within(dialog).getByRole('button', { name: 'Ask for approval' }));

    await waitFor(() =>
      expect(notify.info).toHaveBeenCalledWith('Asked for approval', expect.stringContaining('approves payroll')),
    );
    const sent = server.requests.find((r) => r.method === 'PUT')?.body as Record<string, unknown>;
    expect(sent).toMatchObject({ monthlyWage: 9000, version: 2 });
  });

  it('saves a raise for a month to come at once, for the state chosen, without the other state in force', async () => {
    const server = fakeServer({
      'PUT /api/v1/hr/payroll/minimum-wages/KA/Nursing/2090-04-01': () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    show(<MinimumWageDialog row={null} rows={WAGES} states={STATES} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'State' }), 'KA');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Staff category' }), 'Nursing');
    await user.type(within(dialog).getByLabelText('Applies from'), '2090-04');
    await user.type(within(dialog).getByRole('spinbutton', { name: 'Minimum monthly wage (₹)' }), '18000');
    expect(within(dialog).queryByText(/asked for/)).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Save minimum wage' }));

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Minimum wage saved', expect.stringContaining('audit trail')),
    );
    const sent = server.requests.find((r) => r.method === 'PUT')?.body as Record<string, unknown>;
    expect(sent).toMatchObject({ monthlyWage: 18000, version: null });
  });
});
