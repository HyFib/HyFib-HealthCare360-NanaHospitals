import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { BloodRequestDetail } from './api';

// A blood request part of which was issued, on its screen with the shell, against a fake server. The blood bank, which
// issues the units, closes it when the rest is not needed or cannot be had: no more is issued on it, and what was issued
// stays. Until a unit is issued, the request is cancelled instead, as before, by whoever may ask for blood.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const REQUEST_ID = '0192a000-0000-7000-8000-00000000d101';
const REQUEST = `/api/v1/blood-bank/requests/${REQUEST_ID}`;
const PATIENT_ID = '0192a000-0000-7000-8000-00000000d201';
const NOW = new Date().toISOString();

/** Three units of packed cells from a doctor's order: one issued, one cross-matched and waiting. */
const request = (more: Partial<BloodRequestDetail> = {}): BloodRequestDetail => ({
  id: REQUEST_ID,
  requestNumber: 'BR26-00231',
  patientId: PATIENT_ID,
  uhid: 'NH26000123',
  patientName: 'Asha Devi',
  admissionId: null,
  visitId: null,
  orderItemId: '0192a000-0000-7000-8000-00000000d701',
  componentType: 'PRBC',
  unitsRequested: 3,
  unitsReserved: 1,
  unitsIssued: 1,
  urgency: 'Urgent',
  indication: 'Post-partum haemorrhage, Hb 6.1 g/dL',
  requiredBy: null,
  requestedByName: 'Dr. Meera Iyer',
  haemoglobinGdl: 6.1,
  plateletCount: null,
  patientBloodGroup: 'BPositive',
  groupedAt: NOW,
  groupedByUserId: '0192a000-0000-7000-8000-00000000d301',
  groupedByName: 'Santosh Gaikwad',
  earlierGroup: null,
  firstSampleGroup: null,
  regroupedAt: null,
  groupingHeld: false,
  sampleDrawnAt: NOW,
  sampleDrawnBy: 'Sr. Kavya Menon',
  sampleReceivedAt: NOW,
  firstSampleDrawnAt: null,
  firstSampleDrawnBy: null,
  previousSampleDrawnAt: null,
  previousSampleDrawnBy: null,
  previousSampleReceivedAt: null,
  sampleReplacedAt: null,
  crossMatchDrawnAt: NOW,
  secondSampleRequired: false,
  awaitingSecondSample: false,
  disagreeingSampleGroup: null,
  disagreeingSampleAt: null,
  disagreeingSampleDrawnAt: null,
  disagreeingSampleDrawnBy: null,
  disagreeingSampleRequestNumber: null,
  singleSampleOverrideBy: null,
  singleSampleOverrideByUserId: null,
  singleSampleOverrideAt: null,
  singleSampleOverrideReason: null,
  emergencyReleaseAuthorisedBy: null,
  emergencyReleaseByUserId: null,
  emergencyReleaseAt: null,
  emergencyReleaseReason: null,
  separateVerifier: true,
  status: 'PartiallyIssued',
  cancelReason: null,
  crossMatches: [],
  issues: [],
  version: 5,
  ...more,
});

// What the blood bank officer on duty holds.
const OFFICER: Core.AuthUser = {
  ...STAFF_USER,
  id: '0192a000-0000-7000-8000-00000000d302',
  displayName: 'Priya Nair',
  roles: ['BloodBankOfficer'],
  practitionerId: null,
  permissions: ['bloodbank.read', 'bloodbank.requests.create', 'bloodbank.crossmatch.perform', 'bloodbank.units.issue'],
};

// The doctor who asked for the blood: may ask for it, not issue it.
const DOCTOR: Core.AuthUser = {
  ...STAFF_USER,
  roles: ['Doctor'],
  permissions: ['bloodbank.read', 'bloodbank.requests.create'],
};

const answers = (detail: BloodRequestDetail) => ({
  [`GET ${REQUEST}`]: detail,
  [`GET ${REQUEST}/compatible-units`]: [],
  [`GET /api/v1/patients/${PATIENT_ID}`]: { id: PATIENT_ID, uhid: 'NH26000123', fullName: 'Asha Devi' },
  [`GET /api/v1/patients/${PATIENT_ID}/payer`]: { current: null },
  [`GET /api/v1/emr/patients/${PATIENT_ID}/flags`]: { allergyStatus: 'NotRecorded', allergies: [], alerts: [] },
  'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
});

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a blood request part of which was issued', SCREEN_TESTS, () => {
  it('is closed by the blood bank, with the reason, and then shows as closed with nothing left to issue', async () => {
    let detail = request();
    server = fakeServer({
      ...answers(detail),
      [`GET ${REQUEST}`]: () => detail,
      [`POST ${REQUEST}/close`]: () => {
        detail = request({ status: 'Closed', cancelReason: 'No longer needed', unitsReserved: 0, version: 6 });
        return null;
      },
    });
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, OFFICER);

    await user.click(await screen.findByRole('button', { name: 'Close request' }, SLOW));
    expect(screen.queryByRole('button', { name: 'Cancel request' })).not.toBeInTheDocument();
    const dialog = await screen.findByRole('alertdialog', { name: 'Close this blood request?' });
    expect(
      within(dialog).getByText(
        'The units already issued stay on the record and the bill. No more are issued on this request, and reserved units go back to stock for other patients. The doctor’s order is marked completed.',
      ),
    ).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'No longer needed' }));
    await expectNoAxeViolations();
    await user.click(within(dialog).getByRole('button', { name: 'Close request' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    const sent = server.requests.filter((r) => r.path === `${REQUEST}/close`);
    expect(sent.map((r) => r.body)).toEqual([{ reason: 'No longer needed' }]);

    // The page shows the request as the server now has it: closed, why, and with nothing left to issue or cross-match.
    const closed = await screen.findByText('No longer needed');
    expect(closed.parentElement).toHaveTextContent('Closed');
    expect(screen.queryByRole('button', { name: 'Close request' })).not.toBeInTheDocument();
    expect(screen.queryByText('Issue a unit')).not.toBeInTheDocument();
    expect(screen.queryByText('Compatible units')).not.toBeInTheDocument();
    expect(screen.getByText('1 of 3 issued · 0 reserved (cross-matched)')).toBeInTheDocument();
  });

  it('says nothing of a doctor’s order for a request made without one', async () => {
    server = fakeServer(answers(request({ orderItemId: null })));
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, OFFICER);

    await user.click(await screen.findByRole('button', { name: 'Close request' }, SLOW));
    const dialog = await screen.findByRole('alertdialog', { name: 'Close this blood request?' });
    expect(within(dialog).queryByText(/doctor’s order/)).not.toBeInTheDocument();
  });

  it('stays as it is when the dialog is dismissed, which gives the keyboard back to the button', async () => {
    server = fakeServer(answers(request()));
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, OFFICER);

    const close = await screen.findByRole('button', { name: 'Close request' }, SLOW);
    close.focus();
    await user.keyboard('{Enter}');
    const dialog = await screen.findByRole('alertdialog', { name: 'Close this blood request?' });
    await waitFor(() => expect(dialog).toContainElement(document.activeElement as HTMLElement));
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await waitFor(() => expect(close).toHaveFocus());
    expect(server.requests.map((r) => r.path)).not.toContain(`${REQUEST}/close`);
  });

  it('is not closed by the doctor who asked for the blood, nor cancelled', async () => {
    server = fakeServer(answers(request()));
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, DOCTOR);

    expect(await screen.findByText('1 of 3 issued · 1 reserved (cross-matched)', {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^(Close|Cancel) request$/ })).not.toBeInTheDocument();
  });
});

describe('a blood request none of which was issued', SCREEN_TESTS, () => {
  it('is cancelled, not closed', async () => {
    server = fakeServer(answers(request({ status: 'Ready', unitsIssued: 0 })));
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, OFFICER);

    expect(await screen.findByRole('button', { name: 'Cancel request' }, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Close request' })).not.toBeInTheDocument();
  });
});
