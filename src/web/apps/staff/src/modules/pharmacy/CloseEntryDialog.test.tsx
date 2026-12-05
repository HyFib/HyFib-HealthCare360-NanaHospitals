import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as PharmacyApiModule from './api';
import { isVisitPrescription, pharmacyApi, type QueueEntryDetail } from './api';
import { CloseEntryDialog } from './CloseEntryDialog';

// Closing a prescription in the queue (SRS OPW-05): an out-patient prescription of a visit says why the rest was not
// dispensed, which the visit's pharmacy step needs; an in-patient one, a refill or one of no visit gives only the reason.

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
const navigate = vi.hoisted(() => vi.fn());
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => navigate }));
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof PharmacyApiModule>();
  return { ...actual, pharmacyApi: { ...actual.pharmacyApi, closeEntry: vi.fn() } };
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

const visitEntry = {
  id: 'q1',
  prescriptionNumber: 'NHRX26000042',
  visitId: 'v1',
  isInpatient: false,
  refillOfEntryId: null,
  lines: [{ dispensedQuantity: 10 }],
} as QueueEntryDetail;

describe('CloseEntryDialog', () => {
  it('knows a visit prescription from an in-patient one, a refill and one of no visit', () => {
    expect(isVisitPrescription(visitEntry)).toBe(true);
    expect(isVisitPrescription({ ...visitEntry, isInpatient: true })).toBe(false);
    expect(isVisitPrescription({ ...visitEntry, refillOfEntryId: 'q0' })).toBe(false);
    expect(isVisitPrescription({ ...visitEntry, visitId: null })).toBe(false);
  });

  it('asks why the rest of a visit prescription was not dispensed, and sends it with the reason', async () => {
    vi.mocked(pharmacyApi.closeEntry).mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(wrap(<CloseEntryDialog entry={visitEntry} onClose={vi.fn()} />));

    await user.type(screen.getByRole('textbox', { name: /Reason/ }), 'Cheaper at the shop outside');
    await user.click(screen.getByRole('button', { name: 'Close prescription' }));
    expect(await screen.findByText('Choose why the rest was not dispensed.')).toBeInTheDocument();
    expect(pharmacyApi.closeEntry).not.toHaveBeenCalled();

    await user.click(screen.getByRole('radio', { name: 'The patient bought it outside' }));
    await user.click(screen.getByRole('button', { name: 'Close prescription' }));

    await waitFor(() =>
      expect(pharmacyApi.closeEntry).toHaveBeenCalledWith('q1', 'Cheaper at the shop outside', 'BoughtOutside'),
    );
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Prescription NHRX26000042 closed'));
    expect(navigate).toHaveBeenCalledWith({ to: '/pharmacy/queue', search: { ip: undefined } });
  });

  it('closes an in-patient prescription with the reason alone', async () => {
    vi.mocked(pharmacyApi.closeEntry).mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(wrap(<CloseEntryDialog entry={{ ...visitEntry, isInpatient: true, visitId: null }} onClose={vi.fn()} />));

    expect(screen.queryByRole('radio')).not.toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /Reason/ }), 'Discharged before the rest');
    await user.click(screen.getByRole('button', { name: 'Close prescription' }));

    await waitFor(() => expect(pharmacyApi.closeEntry).toHaveBeenCalledWith('q1', 'Discharged before the rest', null));
  });

  it("shows the server's refusal in the dialog", async () => {
    vi.mocked(pharmacyApi.closeEntry).mockRejectedValue(
      new ApiError({
        status: 422,
        title: 'Business rule violated',
        detail: 'This prescription is already closed.',
        code: 'queue.closed',
      }),
    );
    const user = userEvent.setup();
    render(wrap(<CloseEntryDialog entry={visitEntry} onClose={vi.fn()} />));

    await user.type(screen.getByRole('textbox', { name: /Reason/ }), 'Patient declined the rest');
    await user.click(screen.getByRole('radio', { name: 'The patient declined it' }));
    await user.click(screen.getByRole('button', { name: 'Close prescription' }));

    expect(await screen.findByText('This prescription is already closed.')).toBeInTheDocument();
  });
});
