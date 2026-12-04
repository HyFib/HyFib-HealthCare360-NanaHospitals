import { useSession } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { EndSessionDialog } from './SessionDialogs';

// Ending a video consultation. A doctor whose break-the-glass ran out during the call may no longer open the patient's
// chart: the server ends it all the same and answers 204, with no details, which the dialog passes on as nothing rather
// than as a session. The server is a fake.

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const SESSION_ID = '0192a000-0000-7000-8000-00000000d102';
const onEnded = vi.fn();
const onClose = vi.fn();
let server: ReturnType<typeof fakeServer>;

function showDialog(answer: unknown) {
  server = fakeServer({ [`POST /api/v1/telehealth/sessions/${SESSION_ID}/end`]: answer });
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: STAFF_USER,
    locked: false,
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <Hc360ThemeProvider>
        <EndSessionDialog open sessionId={SESSION_ID} onClose={onClose} onEnded={onEnded} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('ending a video consultation', () => {
  it('passes on the consultation as it ended', async () => {
    const user = userEvent.setup();
    showDialog({ id: SESSION_ID, status: 'Completed' });
    const dialog = await screen.findByRole('alertdialog', { name: 'End the consultation?' });

    await user.click(within(dialog).getByRole('button', { name: 'End consultation' }));

    await waitFor(() => expect(onEnded).toHaveBeenCalledWith(expect.objectContaining({ status: 'Completed' })));
    expect(server.requests.some((r) => r.path.endsWith('/end'))).toBe(true);
  });

  it('passes on nothing when the server ends it without details', async () => {
    const user = userEvent.setup();
    showDialog(null);
    const dialog = await screen.findByRole('alertdialog', { name: 'End the consultation?' });

    await user.click(within(dialog).getByRole('button', { name: 'End consultation' }));

    await waitFor(() => expect(onEnded).toHaveBeenCalledWith(undefined));
    expect(notify.error).not.toHaveBeenCalled();
  });
});
