import type * as Core from '@hc360/core';
import { closeDrafts, draftStorage, draftStorageKey } from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { patientDraftKey } from '@/lib/patientFormDraft';
import { FRONT_OFFICE_ANSWERS, PATIENTS } from './accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from './appScreen';

// An unfinished lab order, admission or surgery booking is kept for the patient it was typed for, and offered again on
// that patient's form only (review W-4): with one draft for every patient, "Restore it" on another patient's new order
// put the first patient back on it.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ASHA = PATIENTS[0]!;
const RAVI = PATIENTS[1]!;

/** Ravi's lab order, typed and not placed, as the form keeps it. */
const RAVIS_ORDER = JSON.stringify({
  value: {
    patient: { id: RAVI.id, uhid: RAVI.uhid, fullName: RAVI.fullName },
    tests: [],
    priority: 'Routine',
    source: 'WalkIn',
    referringDoctorName: '',
    orderingPractitionerId: null,
    clinicalNotes: 'Fasting since 8',
  },
  savedAt: Date.now() - 10 * 60_000,
});

beforeEach(() => {
  stubBrowserApis();
  // As HC360 kept it before (one draft for every patient), and as it keeps it now (under the patient).
  draftStorage.setItem(draftStorageKey(STAFF_USER.id, 'lab-order-new'), RAVIS_ORDER);
  draftStorage.setItem(draftStorageKey(STAFF_USER.id, patientDraftKey('lab-order-new', RAVI.id)), RAVIS_ORDER);
  fakeServer({
    ...FRONT_OFFICE_ANSWERS,
    [`GET /api/v1/patients/${ASHA.id}`]: ASHA,
    [`GET /api/v1/patients/${RAVI.id}`]: RAVI,
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  closeDrafts();
  localStorage.clear();
});

describe("a patient's unfinished lab order", SCREEN_TESTS, () => {
  it("is not offered on another patient's new order", async () => {
    openScreen(`/lab/orders/new?patientId=${ASHA.id}`);

    // The form opens with Asha on it (after "Opening the patient…"), and with whatever draft it offers.
    expect(await screen.findByRole('heading', { name: 'New lab order' }, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
  });

  it("is offered on that patient's new order", async () => {
    openScreen(`/lab/orders/new?patientId=${RAVI.id}`);

    expect(await screen.findByRole('button', { name: 'Restore it' }, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/An order for this patient that was not placed/)).toBeInTheDocument();
  });
});
