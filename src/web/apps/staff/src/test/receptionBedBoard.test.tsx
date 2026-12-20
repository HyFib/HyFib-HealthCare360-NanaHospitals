import type * as Core from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import inpatient from '@/modules/inpatient/manifest';
import { FRONT_OFFICE_ANSWERS } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';

// Nana Hospitals reception checklist, Dec 2026 (Deepan sir's corrections): reception admits the patient, and the IP
// coordinator, not reception, watches the bed board. The board is its own permission, inpatient.bedboard.read, which the
// front office does not hold; admitting (choosing among the vacant beds) needs only inpatient.admissions.admit.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const RECEPTION = {
  ...STAFF_USER,
  roles: ['FrontOffice'],
  permissions: [
    'inpatient.admissions.read',
    'inpatient.admissions.admit',
    'inpatient.admissions.transfer',
    'beds.manage',
    'patients.read',
    'masters.read',
  ],
};

describe('the bed board is its own permission', () => {
  it('shows the Bed board link to whoever holds inpatient.bedboard.read, and Admit patient to whoever may admit', () => {
    const link = (label: string) => inpatient.links.find((l) => l.label === label);
    expect(link('Bed board')?.permission).toBe('inpatient.bedboard.read');
    expect(link('Admit patient')?.permission).toBe('inpatient.admissions.admit');
  });
});

describe('reception without the bed board', SCREEN_TESTS, () => {
  it('says the board is not theirs, and does not ask the server for it', async () => {
    const server = fakeServer(FRONT_OFFICE_ANSWERS);
    openScreen('/inpatient/beds', RECEPTION);

    expect(await screen.findByText("You don't have access to the bed board", undefined, SLOW)).toBeInTheDocument();
    expect(server.requests.some((r) => r.path === '/api/v1/beds/board')).toBe(false);
  });
});
