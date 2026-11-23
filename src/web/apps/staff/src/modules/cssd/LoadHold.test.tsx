import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as CssdApi from './api';
import type { LoadDto, ReleaseHold } from './api';
import { LoadHoldBanner } from './LoadHold';

const releaseLoadEarly = vi.hoisted(() => vi.fn());
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof CssdApi>();
  return { ...actual, cssdApi: { ...actual.cssdApi, releaseLoadEarly } };
});
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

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

const REASON = 'Neck of femur fracture on the table; no other implant set in the hospital';

function loadHeldBy(hold: ReleaseHold): LoadDto {
  return { id: 'l1', cycleNumber: 'NHCS26000401', status: 'Completed', hold } as unknown as LoadDto;
}

function renderBanner(load: LoadDto, canRelease = true) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FluentProvider theme={webLightTheme}>
        <LoadHoldBanner load={load} canRelease={canRelease} />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

describe('LoadHoldBanner', () => {
  beforeEach(() => {
    releaseLoadEarly.mockReset();
    Object.values(notify).forEach((spy) => spy.mockClear());
  });

  it('says why an implant load is held, and offers no early release without a passed integrator', () => {
    renderBanner(
      loadHeldBy({
        code: 'cssd.implant_quarantine',
        message:
          'Implant load: it is released once its biological indicator passes (read 1 to 48 hours after the cycle).',
        canReleaseEarly: false,
        earlyReleaseNeedsIntegrator: true,
      }),
    );

    expect(screen.getByText('Held: implant load waiting for its biological indicator')).toBeInTheDocument();
    expect(screen.getByText(/only on a Class 5 integrator recorded as passed/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Release early' })).not.toBeInTheDocument();
  });

  it('releases a held load early on a clinical reason of at least 10 characters', async () => {
    releaseLoadEarly.mockResolvedValue({ id: 'l1', cycleNumber: 'NHCS26000401' });
    renderBanner(
      loadHeldBy({
        code: 'cssd.implant_quarantine',
        message:
          'Implant load: it is released once its biological indicator passes (read 1 to 48 hours after the cycle).',
        canReleaseEarly: true,
        earlyReleaseNeedsIntegrator: true,
      }),
    );

    await userEvent.click(screen.getByRole('button', { name: 'Release early' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release load NHCS26000401 early?' });
    expect(dialog).toHaveTextContent('on its Class 5 integrator, which passed');
    const confirm = within(dialog).getByRole('button', { name: 'Release early' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Clinical reason/ }), 'Urgent');
    expect(confirm).toBeDisabled();

    await userEvent.clear(within(dialog).getByRole('textbox', { name: /Clinical reason/ }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Clinical reason/ }), REASON);
    await userEvent.click(confirm);

    await waitFor(() => expect(releaseLoadEarly).toHaveBeenCalledWith('l1', REASON));
    await waitFor(() =>
      expect(notify.warning).toHaveBeenCalledWith(
        'Load NHCS26000401 released early',
        'Record the patient each pack is used on: if a biological indicator fails, the recall names them.',
      ),
    );
  });

  it('shows a load in the look-back of a failed BI as never to be released, with no early release', () => {
    renderBanner(
      loadHeldBy({
        code: 'cssd.load_in_lookback',
        message: 'The biological indicator of load NHCS26000399 on Autoclave 1 failed.',
        canReleaseEarly: false,
        earlyReleaseNeedsIntegrator: false,
      }),
    );

    expect(
      screen.getByText('Never to be released: a later biological indicator of this sterilizer failed'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Release early' })).not.toBeInTheDocument();
  });

  it('offers nothing to someone who may not release loads', () => {
    renderBanner(
      loadHeldBy({
        code: 'cssd.bi_overdue',
        message: 'No BI test today.',
        canReleaseEarly: true,
        earlyReleaseNeedsIntegrator: false,
      }),
      false,
    );

    expect(screen.getByText('Held: no current biological indicator test on this sterilizer')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Release early' })).not.toBeInTheDocument();
  });
});
