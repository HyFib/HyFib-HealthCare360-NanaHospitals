import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as WARD_ANSWERS } from '@/test/roleAccess/pharmacy';
import { RECORD_ID } from '@/test/roleAccessIds';

// A ward indent issued after the patient moved (review finding PH-4). The ward raised it from General Ward — Male, bed
// GW-07; the patient is in the ICU now. The IP pharmacist issues it on the indent screen, which reads the stay's ward and
// bed at issue time: the issued dialog sends the medicines to the ICU bed and says the patient has moved.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

/** The admission of the fixtures' ward indent. */
const ADMISSION = '0192a000-0000-7000-8000-00000000d202';
const STAY = `/api/v1/inpatient/admissions/${ADMISSION}`;

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a ward indent issued after the patient moved', SCREEN_TESTS, () => {
  it('reads the stay at issue time, sends the medicines to the bed the patient is in, and says the patient moved', async () => {
    server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...WARD_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
      'POST /api/v1/pharmacy/ip-issues': json(
        { id: '0192a000-0000-7000-8000-00000000f9a1', number: 'IPI2600999', totalAmount: 120 },
        201,
      ),
      [`GET ${STAY}`]: {
        id: ADMISSION,
        admissionNumber: 'IP2600412',
        wardName: 'Intensive Care Unit',
        bedLabel: 'ICU-02',
      },
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/ward-indents/${RECORD_ID}`);

    const issue = await screen.findByRole('button', { name: /to the ward \(F9\)/ }, SLOW);
    expect(await screen.findByText('Raised from General Ward — Male / GW-07', {}, SLOW)).toBeInTheDocument();
    expect(server.requests.some((r) => r.method === 'GET' && r.path === STAY)).toBe(false);

    await user.click(issue);
    const dialog = await screen.findByRole('dialog', { name: 'Issued to the ward' }, SLOW);
    expect(await within(dialog).findByText('Send to Intensive Care Unit / ICU-02', {}, SLOW)).toBeInTheDocument();
    expect(within(dialog).getByText('The patient has moved')).toBeInTheDocument();
    expect(within(dialog).getByText(/The indent was raised from General Ward — Male \/ GW-07/)).toBeInTheDocument();
    expect(server.requests.filter((r) => r.method === 'GET' && r.path === STAY)).not.toHaveLength(0);
  });

  it('does not say where to send them when the stay cannot be read, and labels the ward as raised', async () => {
    server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...WARD_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
      'POST /api/v1/pharmacy/ip-issues': json(
        { id: '0192a000-0000-7000-8000-00000000f9a1', number: 'IPI2600999', totalAmount: 120 },
        201,
      ),
      [`GET ${STAY}`]: json({ title: 'Unavailable' }, 503),
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/ward-indents/${RECORD_ID}`);

    await user.click(await screen.findByRole('button', { name: /to the ward \(F9\)/ }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: 'Issued to the ward' }, SLOW);
    expect(
      await within(dialog).findByText(
        /Raised from General Ward — Male \/ GW-07; the patient's current bed could not be checked/,
        {},
        SLOW,
      ),
    ).toBeInTheDocument();
    expect(within(dialog).queryByText(/^Send to/)).not.toBeInTheDocument();
  });
});
