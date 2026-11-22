import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@hc360/core';
import { QueryClient, QueryClientProvider, queryOptions } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as PharmacyApiModule from './api';
import { pharmacyApi, type QueueEntryDetail, type RefillRequestDto } from './api';
import { ApproveRefillDialog } from './ApproveRefillDialog';
import { AuthorizeRefillsDialog } from './AuthorizeRefillsDialog';
import { isRegistrationLapsed, REFILL_REGISTRATION_LAPSED } from './refillOverride';

// A refill, or recording refills, in the name of a doctor whose medical council registration has lapsed: the server refuses
// (422 refill.prescriber_registration_lapsed) and the screens ask for the clinical reason (at least 10 characters, trimmed),
// then send the same request again with it.

// The allergy and interaction check before an approval finds nothing here: these tests are about the registration.
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof PharmacyApiModule>();
  return {
    ...actual,
    pharmacyApi: { ...actual.pharmacyApi, approveRefill: vi.fn(), authorizeRefills: vi.fn() },
    dispensingSafetyQueries: {
      ...actual.dispensingSafetyQueries,
      refill: (requestId: string) =>
        queryOptions({
          queryKey: ['test', 'refill-safety', requestId],
          queryFn: () => Promise.resolve({ checked: true, isBlocked: false, alerts: [] }),
        }),
    },
  };
});

beforeAll(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

beforeEach(() => {
  vi.clearAllMocks();
});

function wrap(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return (
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    </FluentProvider>
  );
}

const LAPSED_MESSAGE =
  "Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026, and no renewal is on record, so NHRX26000042 cannot be refilled in their name.";

const lapsed = () =>
  new ApiError({
    status: 422,
    title: 'Business rule violated',
    detail: LAPSED_MESSAGE,
    code: REFILL_REGISTRATION_LAPSED,
  });

const request = { id: 'r1', patientName: 'Lakshmi N', prescriptionNumber: 'NHRX26000042' } as RefillRequestDto;
const entry = {
  id: 'q1',
  prescriptionNumber: 'NHRX26000042',
  refillsUsed: 0,
  refillsAuthorized: 0,
  refillValidUntil: null,
} as QueueEntryDetail;

/** Approves once the allergy and interaction check has come back (the button waits for it). */
async function approveAndQueue(user: ReturnType<typeof userEvent.setup>) {
  const button = screen.getByRole('button', { name: 'Approve and queue' });
  await waitFor(() => expect(button).toBeEnabled());
  await user.click(button);
}

describe('isRegistrationLapsed', () => {
  it('recognises the server refusal by its code only', () => {
    expect(isRegistrationLapsed(lapsed())).toBe(true);
    expect(isRegistrationLapsed(new ApiError({ status: 422, title: 'x', code: 'refill.none_left' }))).toBe(false);
    expect(isRegistrationLapsed(new Error('x'))).toBe(false);
  });
});

describe('ApproveRefillDialog', () => {
  it('asks for the clinical reason when the server refuses over a lapsed registration, and sends it trimmed', async () => {
    vi.mocked(pharmacyApi.approveRefill).mockRejectedValueOnce(lapsed()).mockResolvedValueOnce({ queueEntryId: 'e9' });
    const onApproved = vi.fn();
    const onClose = vi.fn();
    const user = userEvent.setup();
    render(wrap(<ApproveRefillDialog request={request} onApproved={onApproved} onClose={onClose} />));

    await approveAndQueue(user);
    expect(pharmacyApi.approveRefill).toHaveBeenLastCalledWith('r1', {
      overrideReason: undefined,
      safetyOverrideReason: null,
    });
    expect(await screen.findByText(/registration no\. 54321 expired on 15 Oct 2026/)).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();

    const approve = screen.getByRole('button', { name: 'Approve the refill anyway' });
    await user.type(screen.getByRole('textbox', { name: /Clinical reason/ }), '  short  ');
    expect(approve).toBeDisabled();
    await user.clear(screen.getByRole('textbox', { name: /Clinical reason/ }));
    await user.type(screen.getByRole('textbox', { name: /Clinical reason/ }), '  Chronic BP, no gap in therapy  ');
    await user.click(approve);

    expect(pharmacyApi.approveRefill).toHaveBeenLastCalledWith('r1', {
      overrideReason: 'Chronic BP, no gap in therapy',
      safetyOverrideReason: null,
    });
    expect(pharmacyApi.approveRefill).toHaveBeenCalledTimes(2);
    expect(onApproved).toHaveBeenCalledWith('e9', []);
  });

  it('approves at once, with no reason, when the registration is fine', async () => {
    vi.mocked(pharmacyApi.approveRefill).mockResolvedValueOnce({ queueEntryId: 'e9' });
    const onApproved = vi.fn();
    const user = userEvent.setup();
    render(wrap(<ApproveRefillDialog request={request} onApproved={onApproved} onClose={vi.fn()} />));

    await approveAndQueue(user);

    expect(pharmacyApi.approveRefill).toHaveBeenCalledWith('r1', {
      overrideReason: undefined,
      safetyOverrideReason: null,
    });
    expect(screen.queryByRole('textbox', { name: /Clinical reason/ })).not.toBeInTheDocument();
  });
});

describe('AuthorizeRefillsDialog', () => {
  it('asks for the clinical reason when the server refuses over a lapsed registration, and sends the same authorisation with it', async () => {
    vi.mocked(pharmacyApi.authorizeRefills).mockRejectedValueOnce(lapsed()).mockResolvedValueOnce(undefined);
    const onClose = vi.fn();
    const user = userEvent.setup();
    render(wrap(<AuthorizeRefillsDialog entry={entry} onClose={onClose} />));

    await user.type(screen.getByLabelText(/Authorised by/), 'Dr. Mehta, by phone');
    await user.click(screen.getByRole('button', { name: 'Authorise' }));
    expect(await screen.findByText(/registration no\. 54321 expired on 15 Oct 2026/)).toBeInTheDocument();
    const first = vi.mocked(pharmacyApi.authorizeRefills).mock.calls[0]![1];
    expect(first.overrideReason).toBeUndefined();

    await user.type(screen.getByRole('textbox', { name: /Clinical reason/ }), '  Chronic BP, no gap in therapy ');
    await user.click(screen.getByRole('button', { name: 'Record the refills anyway' }));

    expect(pharmacyApi.authorizeRefills).toHaveBeenCalledTimes(2);
    const second = vi.mocked(pharmacyApi.authorizeRefills).mock.calls[1]![1];
    expect(second).toEqual({ ...first, overrideReason: 'Chronic BP, no gap in therapy' });
    expect(onClose).toHaveBeenCalled();
  });
});
