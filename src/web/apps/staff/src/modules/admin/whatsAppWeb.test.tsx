import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { FakeRequest } from '@/test/fakeApi';
import {
  commandOutcome,
  statusRefetchInterval,
  testPhone,
  waitForCommand,
  whatsAppWebStateDisplay,
  type WhatsAppWebCommand,
  type WhatsAppWebStatus,
} from './whatsAppWebApi';

// Integrations › WhatsApp Web (SRS WAW-02, WAW-08), whole with the shell, against a fake server: the risks acknowledged
// before anything is sent, the QR code while the session waits to be linked, relink, and a test message followed until
// the server that runs the session has sent it.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const BASE = '/api/v1/admin/integrations/whatsapp-web';
const STATEMENT = 'WhatsApp Web is not an API. Automating WhatsApp Web breaches WhatsApp’s terms of service.';
const QR_IMAGE = 'data:image/png;base64,iVBORw0KGgo=';

const status = (overrides: Partial<WhatsAppWebStatus> = {}): WhatsAppWebStatus => ({
  chosen: true,
  state: 'NeedsQr',
  stateSince: '2026-12-05T04:00:00Z',
  detail: null,
  live: true,
  server: 'HC360-APP1',
  hasQr: true,
  sentToday: 12,
  lastSentAt: '2026-12-05T03:55:00Z',
  limits: {
    minimumSecondsBetweenSends: 30,
    jitterSeconds: 30,
    dailyCap: 200,
    perRecipientDailyCap: 5,
    alertAfterMinutes: 30,
    scanForOptOuts: true,
  },
  selectorVersion: '2026.12',
  shippedSelectorVersion: '2026.12',
  statement: STATEMENT,
  statementVersion: '1',
  acknowledgement: null,
  lastCommand: null,
  ...overrides,
});

const command = (overrides: Partial<WhatsAppWebCommand>): WhatsAppWebCommand => ({
  id: '0192a000-0000-7000-8000-00000000e001',
  kind: 'Test',
  requestedAt: '2026-12-05T04:01:00Z',
  completedAt: null,
  succeeded: null,
  result: null,
  ...overrides,
});

const RELINK = command({ id: '0192a000-0000-7000-8000-00000000e002', kind: 'Relink' });

const ACKNOWLEDGED = {
  statementVersion: '1',
  acknowledgedBy: '0192a000-0000-7000-8000-0000000000a1',
  acknowledgedByName: 'Asha Rao',
  acknowledgedAt: '2026-12-05T04:02:00Z',
};

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const posted = (path: string) => server.requests.filter((r: FakeRequest) => r.method === 'POST' && r.path === path);

describe('WhatsApp Web screen', SCREEN_TESTS, () => {
  it('shows the risks and the QR code, and records an administrator’s acknowledgement only once the box is ticked', async () => {
    let acknowledged = false;
    server = fakeServer({
      [`GET ${BASE}`]: () => status({ acknowledgement: acknowledged ? ACKNOWLEDGED : null }),
      [`GET ${BASE}/qr`]: { image: QR_IMAGE, expiresAt: '2026-12-05T04:00:20Z' },
      [`POST ${BASE}/acknowledgement`]: () => {
        acknowledged = true;
        return ACKNOWLEDGED;
      },
    });
    const user = userEvent.setup();
    openScreen('/admin/integrations/whatsapp-web');

    expect(await screen.findByText(STATEMENT, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('Waiting to be linked')).toBeInTheDocument();
    const qr = await screen.findByRole('img', { name: /QR code that links the hospital’s WhatsApp Business app/ });
    expect(qr).toHaveAttribute('src', QR_IMAGE);
    expect(screen.getByText(/Nobody has acknowledged this statement yet/)).toBeInTheDocument();
    await expectNoAxeViolations();

    const acknowledge = screen.getByRole('button', { name: 'Acknowledge the risks' });
    expect(acknowledge).toBeDisabled();
    await user.click(screen.getByRole('checkbox', { name: /accept these risks for the hospital/ }));
    await user.click(acknowledge);

    expect(await screen.findByText('Asha Rao')).toBeInTheDocument();
    expect(posted(`${BASE}/acknowledgement`).map((r) => r.body)).toEqual([{ statementVersion: '1', accept: true }]);
    expect(screen.queryByRole('button', { name: 'Acknowledge the risks' })).not.toBeInTheDocument();
  });

  it('asks for a relink after confirming, and sends a test message, saying how it went once the session has sent it', async () => {
    let looks = 0;
    server = fakeServer({
      [`GET ${BASE}`]: status({ state: 'Linked', hasQr: false, acknowledgement: ACKNOWLEDGED }),
      [`POST ${BASE}/relink`]: RELINK,
      [`POST ${BASE}/self-test`]: command({}),
      [`GET ${BASE}/commands/*`]: (request: FakeRequest) =>
        request.path.endsWith(RELINK.id)
          ? {
              ...RELINK,
              completedAt: '2026-12-05T04:01:10Z',
              succeeded: true,
              result: 'Relinking: scan the new QR code.',
            }
          : (looks += 1) > 1
            ? command({ completedAt: '2026-12-05T04:01:40Z', succeeded: true, result: 'The test message was sent.' })
            : command({}),
    });
    const user = userEvent.setup();
    openScreen('/admin/integrations/whatsapp-web');

    expect(await screen.findByText('Linked', {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('img', { name: /QR code/ })).not.toBeInTheDocument();
    expect(screen.getByText('12 of 200')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Relink' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Relink WhatsApp Web?' });
    // The confirmation hides the rest of the page a moment after it opens, and shows it again a moment after it closes
    // (Fluent's modal, 250 ms each way). The relink's outcome can show before then: confirmed once the page is hidden,
    // as on a slow machine (CI), the page is read only once it shows again.
    await waitFor(() => expect(document.querySelector('body > div[aria-hidden="true"]')).not.toBeNull(), SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Relink' }));
    expect(await screen.findByText(/Relinking: scan the new QR code/)).toBeInTheDocument();
    expect(posted(`${BASE}/relink`)).toHaveLength(1);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await waitFor(() => expect(document.querySelector('body > div[aria-hidden="true"]')).toBeNull(), SLOW);

    await user.click(screen.getByRole('button', { name: 'Send test' }));
    expect(await screen.findByText(/Enter the mobile number to send the test to/)).toBeInTheDocument();
    expect(posted(`${BASE}/self-test`)).toEqual([]);

    await user.type(screen.getByRole('textbox', { name: 'Mobile number' }), '98765 43210');
    await user.click(screen.getByRole('button', { name: 'Send test' }));

    expect(await screen.findByText('The test message was sent.', {}, SLOW)).toBeInTheDocument();
    expect(posted(`${BASE}/self-test`).map((r) => r.body)).toEqual([{ phone: '+919876543210' }]);
  });
});

describe('WhatsApp Web display', () => {
  it('says what each state means and what to do', () => {
    const base = { chosen: true, live: true };
    expect(whatsAppWebStateDisplay({ ...base, state: 'Linked' })).toMatchObject({ label: 'Linked', tone: 'success' });
    expect(whatsAppWebStateDisplay({ ...base, state: 'NeedsQr' }).hint).toMatch(/Linked devices/);
    expect(whatsAppWebStateDisplay({ ...base, state: 'Disconnected' })).toMatchObject({ label: 'Phone offline' });
    expect(whatsAppWebStateDisplay({ ...base, state: 'LoggedOut' }).hint).toMatch(/Relink/);
    expect(whatsAppWebStateDisplay({ ...base, state: 'Failed' }).tone).toBe('danger');
    expect(whatsAppWebStateDisplay({ ...base, live: false, state: 'Linked' }).label).toBe('Not running');
    expect(whatsAppWebStateDisplay({ ...base, state: 'NotRunning' }).label).toBe('Not running');
    expect(whatsAppWebStateDisplay({ ...base, chosen: false, state: 'Linked' }).label).toBe('Not chosen');
  });

  it('looks again every 3 seconds while waiting to be linked, and every 15 otherwise', () => {
    expect(statusRefetchInterval({ state: 'NeedsQr' })).toBe(3_000);
    expect(statusRefetchInterval({ state: 'Starting' })).toBe(3_000);
    expect(statusRefetchInterval({ state: 'Linked' })).toBe(15_000);
    expect(statusRefetchInterval(undefined)).toBe(15_000);
  });

  it('tells a request carried out from one still waiting, and checks the test’s number', () => {
    expect(commandOutcome(command({}))).toBeNull();
    expect(
      commandOutcome(command({ completedAt: '2026-12-05T04:02:00Z', succeeded: false, result: 'Not linked.' })),
    ).toEqual({
      tone: 'danger',
      text: 'Not linked.',
    });
    expect(commandOutcome(command({ completedAt: '2026-12-05T04:02:00Z', succeeded: true }))?.text).toBe('Done.');
    expect(testPhone('98765 43210')).toEqual({ phone: '+919876543210' });
    expect(testPhone('12')).toHaveProperty('problem');
  });

  it('follows a request until it is carried out, and gives up after a while with it as it last stood', async () => {
    let looks = 0;
    server = fakeServer({
      [`GET ${BASE}/commands/*`]: () =>
        (looks += 1) >= 3 ? command({ completedAt: '2026-12-05T04:02:00Z', succeeded: true }) : command({}),
    });

    expect((await waitForCommand('e001', { everyMs: 1 })).succeeded).toBe(true);
    expect(looks).toBe(3);

    looks = -100;
    expect((await waitForCommand('e001', { everyMs: 1, timeoutMs: 5 })).completedAt).toBeNull();
  });
});
