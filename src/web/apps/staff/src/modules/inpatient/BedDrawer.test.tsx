import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactElement } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as InpatientApi from './api';
import { BedDrawer } from './BedDrawer';

// A bed is sent for cleaning with the version it had when the user opened the dialog, so a change made meanwhile (the
// bed blocked by someone else, say) makes the server refuse it as stale rather than act on what the user did not see.

const sendForCleaning = vi.hoisted(() => vi.fn());
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof InpatientApi>();
  return { ...actual, bedApi: { ...actual.bedApi, sendForCleaning } };
});
vi.mock('./hooks', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  useInpatientPermissions: () => ({
    read: false,
    board: true,
    admit: false,
    transfer: false,
    discharge: false,
    masters: false,
    manageBeds: true,
    housekeeping: false,
    chart: false,
    mar: false,
  }),
}));
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => vi.fn() }));
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const bed = (version: number): InpatientApi.BedBoardItem => ({
  bedId: 'b1',
  label: 'GWM-07',
  roomNumber: null,
  status: 'Vacant',
  statusReason: null,
  statusChangedAt: null,
  hasOxygen: true,
  hasVentilator: false,
  hasMonitor: false,
  reservedUntil: null,
  occupant: null,
  alerts: [],
  version,
});

const ward = { wardId: 'w1', name: 'General Ward — Male' };

function wrap(ui: ReactElement, client: QueryClient) {
  return (
    <QueryClientProvider client={client}>
      <FluentProvider theme={webLightTheme}>{ui}</FluentProvider>
    </QueryClientProvider>
  );
}

beforeEach(() => {
  sendForCleaning.mockReset();
  sendForCleaning.mockResolvedValue({});
});

describe('sending a bed for cleaning', () => {
  it('sends the version the bed had when the dialog opened, not the one it has by the time it is confirmed', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = render(wrap(<BedDrawer bed={bed(3)} ward={ward} onClose={vi.fn()} />, client));

    await userEvent.click(screen.getByRole('button', { name: 'Send for cleaning' }));
    // The board refreshes while the dialog is open: the bed has changed meanwhile.
    view.rerender(wrap(<BedDrawer bed={bed(4)} ward={ward} onClose={vi.fn()} />, client));
    // The dialog's own button, the last one so named (the dialog opens over the drawer).
    await screen.findByRole('textbox', { name: /Note/ });
    await userEvent.click(screen.getAllByRole('button', { name: 'Send for cleaning' }).at(-1)!);

    await waitFor(() => expect(sendForCleaning).toHaveBeenCalledTimes(1));
    expect(sendForCleaning).toHaveBeenCalledWith('b1', null, 3);
  });
});
