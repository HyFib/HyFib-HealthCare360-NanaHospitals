import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as RADIOLOGY_ANSWERS } from '@/test/roleAccess/radiology';
import { access } from '@/test/serverRoutes';
import { RADIOLOGY_PERMISSIONS } from './api';

// A study's images are for those the server shows them to (`radiology.images.view`: doctors, radiographers and
// radiologists, server `RadiologyImageEndpoints`). A nurse reads the worklist and the report, so the worklist's row
// menu does not offer them the images the viewer would refuse.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const as = (role: string) => ({ ...STAFF_USER, roles: [role], permissions: [...access.roles[role]!] });

beforeEach(() => {
  stubBrowserApis();
  fakeServer(RADIOLOGY_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function rowMenu(role: string) {
  const user = userEvent.setup();
  openScreen('/radiology', as(role));
  await user.click(
    await screen.findByRole('button', { name: 'More for CT abdomen and pelvis with contrast, Asha Devi' }, SLOW),
  );
  return screen.findByRole('menu');
}

describe('the imaging worklist row menu', SCREEN_TESTS, () => {
  it('offers the images to a radiologist', async () => {
    expect(access.roles.Radiologist).toContain(RADIOLOGY_PERMISSIONS.images);
    const menu = await rowMenu('Radiologist');

    expect(within(menu).getByRole('menuitem', { name: 'Open study and report' })).toBeInTheDocument();
    expect(within(menu).getByRole('menuitem', { name: 'View images' })).toBeInTheDocument();
  });

  it('does not offer the images to a nurse, who reads the report', async () => {
    expect(access.roles.Nurse).not.toContain(RADIOLOGY_PERMISSIONS.images);
    const menu = await rowMenu('Nurse');

    expect(within(menu).getByRole('menuitem', { name: 'Open study and report' })).toBeInTheDocument();
    expect(within(menu).queryByRole('menuitem', { name: 'View images' })).not.toBeInTheDocument();
  });
});
