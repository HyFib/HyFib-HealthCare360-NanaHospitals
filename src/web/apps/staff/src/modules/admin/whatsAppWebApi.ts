import { normalizePhone } from '@hc360/core';
import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { Tone } from './integrationsApi';

/**
 * The WhatsApp Web provider's page (src/server/HyFib.HealthCare360.Integrations/Features/Admin/WhatsAppWebEndpoints.cs,
 * SRS WAW-08), permission `admin.integrations.manage`. WhatsApp Web is not an API: HC360 drives the hospital's own
 * WhatsApp Business app, linked as a device, which breaches WhatsApp's terms of service, and WhatsApp can ban the number
 * for it. The session runs on the server that runs the background jobs; these calls read what it published and leave it
 * requests (relink, log out, test), which it carries out within seconds.
 */

/** WhatsAppWebState on the server, or NotRunning when no server ever ran the session. */
export type WhatsAppWebState =
  'NotRunning' | 'Stopped' | 'Starting' | 'NeedsQr' | 'Linked' | 'Disconnected' | 'LoggedOut' | 'Failed';

export type WhatsAppWebCommandKind = 'Relink' | 'LogOut' | 'Test';

/** The pacing and caps in force (WhatsAppWebLimitsDto), after the bounds the server holds them to. */
export interface WhatsAppWebLimits {
  minimumSecondsBetweenSends: number;
  jitterSeconds: number;
  dailyCap: number;
  perRecipientDailyCap: number;
  alertAfterMinutes: number;
  scanForOptOuts: boolean;
}

/** Who acknowledged the risks, when, and which version of the statement. */
export interface WhatsAppWebAcknowledgement {
  statementVersion: string;
  acknowledgedBy: string | null;
  acknowledgedByName: string;
  acknowledgedAt: string;
}

/** A request to the session and, once carried out, how it went. */
export interface WhatsAppWebCommand {
  id: string;
  kind: WhatsAppWebCommandKind;
  requestedAt: string;
  completedAt: string | null;
  succeeded: boolean | null;
  result: string | null;
}

/** WhatsAppWebStatusDto. */
export interface WhatsAppWebStatus {
  /** WhatsApp is on in the settings for all facilities and WhatsApp Web is its provider. */
  chosen: boolean;
  state: WhatsAppWebState | (string & {});
  stateSince: string | null;
  detail: string | null;
  /** False once the server that ran the session stopped publishing its state. */
  live: boolean;
  server: string | null;
  hasQr: boolean;
  sentToday: number;
  lastSentAt: string | null;
  limits: WhatsAppWebLimits;
  selectorVersion: string;
  shippedSelectorVersion: string;
  /** What an administrator acknowledges before anything is sent, in the server's words. */
  statement: string;
  statementVersion: string;
  /** The acknowledgement of the current statement, or null. */
  acknowledgement: WhatsAppWebAcknowledgement | null;
  lastCommand: WhatsAppWebCommand | null;
}

/** The QR code to scan, a PNG data URL, and when WhatsApp replaces it. */
export interface WhatsAppWebQr {
  image: string;
  expiresAt: string | null;
}

const BASE = '/api/v1/admin/integrations/whatsapp-web';

export const whatsAppWebKeys = {
  all: ['admin', 'integrations', 'whatsapp-web'] as const,
  status: ['admin', 'integrations', 'whatsapp-web', 'status'] as const,
  qr: ['admin', 'integrations', 'whatsapp-web', 'qr'] as const,
};

/** Every 3 seconds while the session starts or waits to be linked, so the QR code and "Linked" show at once; else 15. */
export function statusRefetchInterval(status: Pick<WhatsAppWebStatus, 'state'> | undefined): number {
  return status?.state === 'Starting' || status?.state === 'NeedsQr' ? 3_000 : 15_000;
}

export const whatsAppWebQueries = {
  status: () =>
    queryOptions({
      queryKey: whatsAppWebKeys.status,
      queryFn: ({ signal }) => api.get<WhatsAppWebStatus>(BASE, { signal }),
      refetchInterval: (query) => statusRefetchInterval(query.state.data),
    }),
  /** WhatsApp shows a new code every 20 seconds or so: it is asked for again every 3, and never kept once off screen. */
  qr: () =>
    queryOptions({
      queryKey: whatsAppWebKeys.qr,
      queryFn: ({ signal }) => api.get<WhatsAppWebQr>(`${BASE}/qr`, { signal }),
      refetchInterval: 3_000,
      gcTime: 0,
      retry: false,
    }),
};

export const whatsAppWebApi = {
  relink: () => api.post<WhatsAppWebCommand>(`${BASE}/relink`),
  logOut: () => api.post<WhatsAppWebCommand>(`${BASE}/logout`),
  test: (phone: string) => api.post<WhatsAppWebCommand>(`${BASE}/self-test`, { phone }),
  acknowledge: (statementVersion: string) =>
    api.post<WhatsAppWebAcknowledgement>(`${BASE}/acknowledgement`, { statementVersion, accept: true }),
  command: (id: string) => api.get<WhatsAppWebCommand>(`${BASE}/commands/${encodeURIComponent(id)}`),
};

/**
 * Follows a request until the session has carried it out: asks every `everyMs` (2 seconds), for at most `timeoutMs`
 * (3 minutes, as a test waits its turn), and gives back the request as it last stood.
 */
export async function waitForCommand(
  id: string,
  { everyMs = 2_000, timeoutMs = 180_000 }: { everyMs?: number; timeoutMs?: number } = {},
): Promise<WhatsAppWebCommand> {
  const until = Date.now() + timeoutMs;
  for (;;) {
    const command = await whatsAppWebApi.command(id);
    if (command.completedAt || Date.now() + everyMs > until) {
      return command;
    }
    await new Promise((resolve) => setTimeout(resolve, everyMs));
  }
}

/** The test's number in E.164, or why it can't be used. */
export function testPhone(input: string): { phone: string } | { problem: string } {
  const phone = normalizePhone(input);
  return phone ? { phone } : { problem: 'Enter the mobile number to send the test to, for example 98765 43210.' };
}

/** The session's state in words, its badge colour and what to do about it. */
export function whatsAppWebStateDisplay(status: Pick<WhatsAppWebStatus, 'state' | 'live' | 'chosen'>): {
  label: string;
  tone: Tone;
  hint: string;
} {
  if (!status.chosen) {
    return {
      label: 'Not chosen',
      tone: 'subtle',
      hint: 'WhatsApp Web is not the provider in the WhatsApp settings for all facilities, so its session does not run.',
    };
  }
  if (!status.live || status.state === 'NotRunning') {
    return {
      label: 'Not running',
      tone: 'warning',
      hint: 'No server runs the session now. The server that runs the background jobs starts it within a minute once its risks are acknowledged.',
    };
  }
  switch (status.state) {
    case 'Starting':
      return { label: 'Starting', tone: 'informative', hint: 'The browser is opening WhatsApp Web.' };
    case 'NeedsQr':
      return {
        label: 'Waiting to be linked',
        tone: 'warning',
        hint: 'Scan the QR code with the hospital’s WhatsApp Business app: Settings › Linked devices › Link a device.',
      };
    case 'Linked':
      return {
        label: 'Linked',
        tone: 'success',
        hint: 'Messages go out through the hospital’s WhatsApp Business app, slowly and within the daily caps.',
      };
    case 'Disconnected':
      return {
        label: 'Phone offline',
        tone: 'danger',
        hint: 'WhatsApp Web lost its connection to the phone or the internet. Check that the phone is on and online. Messages wait meanwhile.',
      };
    case 'LoggedOut':
      return {
        label: 'Logged out',
        tone: 'danger',
        hint: 'The device was unlinked, from the phone or here. Press Relink and scan the new QR code. Messages wait meanwhile.',
      };
    case 'Failed':
      return {
        label: 'Failed',
        tone: 'danger',
        hint: 'The browser could not run WhatsApp Web. HC360 starts it again after a pause; the details say why it stopped.',
      };
    case 'Stopped':
      return { label: 'Stopped', tone: 'subtle', hint: 'The session is not running; the details say why.' };
    default:
      return { label: status.state, tone: 'informative', hint: '' };
  }
}

/** What a request did, once carried out; null while it waits. */
export function commandOutcome(command: WhatsAppWebCommand): { tone: 'success' | 'danger'; text: string } | null {
  if (!command.completedAt) {
    return null;
  }
  const fallback = command.succeeded ? 'Done.' : 'It could not be done.';
  return { tone: command.succeeded ? 'success' : 'danger', text: command.result?.trim() || fallback };
}

export const COMMAND_LABELS: Record<WhatsAppWebCommandKind, string> = {
  Relink: 'Relink',
  LogOut: 'Log out',
  Test: 'Test message',
};
