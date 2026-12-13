import type * as Core from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as PATIENT_ANSWERS } from '@/test/roleAccess/patients';
import { RECORD_ID } from '@/test/roleAccessIds';

// The patient profile's Portal access tab follows the patient portal's feature switch (Hospital setup > Features), as
// the ABDM records tab follows its own: switched off, patients cannot sign in to the portal at all, so there is no
// portal access to manage. An address that asks for the tab opens the overview instead.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const FRONT_OFFICE = { ...STAFF_USER, roles: ['FrontOffice'], permissions: ['patients.read', 'patients.consents'] };

function serve(portal: boolean) {
  fakeServer({ ...PATIENT_ANSWERS, 'GET /api/v1/settings/public': { 'features.patientPortal': portal } });
}

beforeEach(() => stubBrowserApis());

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the Portal access tab of the patient profile', SCREEN_TESTS, () => {
  it('is offered while the patient portal is on', async () => {
    serve(true);
    openScreen(`/patients/${RECORD_ID}`, FRONT_OFFICE);

    expect(await screen.findByRole('tab', { name: 'Portal access' }, SLOW)).toBeInTheDocument();
  });

  it('is not offered while the patient portal is switched off', async () => {
    serve(false);
    openScreen(`/patients/${RECORD_ID}`, FRONT_OFFICE);

    expect(await screen.findByRole('tab', { name: 'Identity' }, SLOW)).toBeInTheDocument();
    // The switch is read with the profile; once known, the tab is gone.
    await vi.waitFor(() => expect(screen.queryByRole('tab', { name: 'Portal access' })).not.toBeInTheDocument(), SLOW);
  });

  it('opens the overview, not the portal access, at the tab’s address while the portal is switched off', async () => {
    serve(false);
    openScreen(`/patients/${RECORD_ID}?tab=portal`, FRONT_OFFICE);

    await vi.waitFor(
      () => expect(screen.getByRole('tab', { name: 'Overview' })).toHaveAttribute('aria-selected', 'true'),
      SLOW,
    );
    expect(screen.queryByRole('tab', { name: 'Portal access' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Who sees the records in the portal' })).not.toBeInTheDocument();
  });
});
