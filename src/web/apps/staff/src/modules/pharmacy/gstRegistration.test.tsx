import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError, hasPermission, todayIso, type AuthUser } from '@hc360/core';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import serverAccess from '@/test/serverAccess.json';
import type * as Registration from './gstRegistration';
import { gstRegistrationApi, type PharmacyGstRegistrationView } from './gstRegistration';
import { GstRegistrationForm } from './GstRegistrationForm';
import manifest from './manifest';

vi.mock('./gstRegistration', async (importOriginal) => ({
  ...(await importOriginal<typeof Registration>()),
  gstRegistrationApi: { save: vi.fn(() => Promise.resolve()) },
}));

// A made-up registration: no hospital's.
const GSTIN = '33AABCP5678G1ZB';
const NOT_SET: PharmacyGstRegistrationView = { registration: {}, inForce: false };
const LATER = '2099-04-01';
const PLANNED: PharmacyGstRegistrationView = {
  registration: { gstin: GSTIN, legalName: 'Test Pharmacy', effectiveFrom: LATER, version: 7 },
  inForce: false,
};

const field = (name: string | RegExp) => screen.getByRole('textbox', { name });
const startDate = () => screen.getByLabelText(/^Start date/);
const save = () => userEvent.click(screen.getByRole('button', { name: 'Save' }));

function show(view: PharmacyGstRegistrationView) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FluentProvider theme={webLightTheme}>
        <GstRegistrationForm view={view} />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

async function fill(date: string) {
  await userEvent.type(field(/^GSTIN/), GSTIN.toLowerCase());
  await userEvent.type(field(/^Legal name/), 'Test Pharmacy');
  await userEvent.type(startDate(), date);
}

beforeEach(() => {
  vi.mocked(gstRegistrationApi.save).mockReset().mockResolvedValue(undefined);
});

describe("the pharmacy's GST registration", () => {
  it('starts empty, and saves the GSTIN, names and start date', async () => {
    show(NOT_SET);
    expect(screen.getByText(/^Not set: the pharmacy sells under the hospital's GSTIN/)).toBeInTheDocument();
    expect(field(/^GSTIN/)).toHaveValue('');
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

    await fill(LATER);
    await userEvent.type(field(/^Trade name/), 'Test Medicals');
    await save();

    await waitFor(() =>
      expect(gstRegistrationApi.save).toHaveBeenCalledWith({
        gstin: GSTIN,
        legalName: 'Test Pharmacy',
        tradeName: 'Test Medicals',
        effectiveFrom: LATER,
        version: undefined,
      }),
    );
  });

  it('refuses a mistyped GSTIN, a missing name and a day in the past', async () => {
    show(NOT_SET);
    await userEvent.type(field(/^GSTIN/), '33AABCP5678G1ZC');
    await userEvent.type(startDate(), '2020-01-01');
    await save();

    expect(await screen.findByText(/^This GSTIN does not check/)).toBeInTheDocument();
    expect(screen.getByText("Enter the legal name the pharmacy's registration is in.")).toBeInTheDocument();
    expect(screen.getByText('Choose today or a later day.')).toBeInTheDocument();
    expect(gstRegistrationApi.save).not.toHaveBeenCalled();
  });

  it('asks before starting today, which cannot be taken back', async () => {
    show(NOT_SET);
    await fill(todayIso());
    await save();

    const question = await screen.findByRole('alertdialog', { name: "Start under the pharmacy's GSTIN today?" });
    expect(gstRegistrationApi.save).not.toHaveBeenCalled();
    await userEvent.click(within(question).getByRole('button', { name: 'Start today' }));
    await waitFor(() => expect(gstRegistrationApi.save).toHaveBeenCalledTimes(1));
  });

  it('can be cancelled before its day by emptying it, with the version it was read at', async () => {
    show(PLANNED);
    await userEvent.clear(field(/^GSTIN/));
    await userEvent.clear(field(/^Legal name/));
    await userEvent.clear(startDate());
    await save();

    await waitFor(() =>
      expect(gstRegistrationApi.save).toHaveBeenCalledWith({
        gstin: null,
        legalName: null,
        tradeName: null,
        effectiveFrom: null,
        version: 7,
      }),
    );
  });

  it('lets only the names change once invoices are issued under it', async () => {
    show({ registration: { ...PLANNED.registration, effectiveFrom: '2026-04-01' }, inForce: true });
    expect(field(/^GSTIN/)).toBeDisabled();
    expect(startDate()).toBeDisabled();

    await userEvent.type(field(/^Legal name/), ' LLP');
    await save();

    await waitFor(() =>
      expect(gstRegistrationApi.save).toHaveBeenCalledWith({
        gstin: GSTIN,
        legalName: 'Test Pharmacy LLP',
        tradeName: null,
        effectiveFrom: '2026-04-01',
        version: 7,
      }),
    );
  });

  it('says why the server refused it', async () => {
    vi.mocked(gstRegistrationApi.save).mockRejectedValue(
      new ApiError({
        status: 422,
        title: 'Not saved',
        detail: "Enter the hospital's own GSTIN first.",
        code: 'gst.facility_gstin',
      }),
    );
    show(NOT_SET);
    await fill(LATER);
    await save();
    expect(await screen.findByText(/Enter the hospital's own GSTIN first\./)).toBeInTheDocument();
  });
});

describe('the GST registration link', () => {
  it('is shown to administrators only', () => {
    const link = manifest.links.find((l) => l.to === '/pharmacy/gst-registration')!;
    const roles = Object.entries(serverAccess.roles).filter(([, permissions]) =>
      hasPermission({ permissions } as unknown as AuthUser, link.permission),
    );
    expect(roles.map(([name]) => name).sort()).toEqual(['HospitalAdmin', 'SuperAdmin']);
  });
});
