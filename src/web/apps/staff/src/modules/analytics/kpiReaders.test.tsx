import type * as Core from '@hc360/core';
import type * as EChartModule from '@/lib/EChart';
import { cleanup, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { visibleModules } from '@/lib/modules';
import { SHELL_SCREEN_ANSWERS } from '@/test/accessibility/fixtures/shell';
import { fakeServer, openScreen, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { access, reads, ruleFor } from '@/test/serverRoutes';
import { KPI_READERS } from './labels';
import manifest from './manifest';

// The server gives the hospital's headline figures (GET /api/v1/analytics/kpis) only to a reader of MIS, clinical or
// finance reports (KpiService). The pharmacy's report permissions, which the front office and the pharmacist hold, are
// refused there, yet the home page's snapshot and the executive dashboard asked for them, and showed the refusal: the
// end-to-end roles journey found it on the front office's and the pharmacist's home pages (docs/reviews/FIXES-2026-12-06.md).

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
// jsdom has no canvas to draw the daily trend's chart on.
vi.mock('@/lib/EChart', async (importOriginal) => ({
  ...(await importOriginal<typeof EChartModule>()),
  EChart: () => null,
}));

const KPIS = '/api/v1/analytics/kpis';
const CATALOGUE = '/api/v1/analytics/reports';

/** A user with a built-in role's permissions, as the server seeds them (serverAccess.json). */
const withRole = (role: string) => {
  const permissions = access.roles[role];
  expect(permissions, role).toBeDefined();
  return { ...STAFF_USER, roles: [role], permissions: permissions! };
};

const homeWidgets = (permissions: string[]) =>
  visibleModules({ ...STAFF_USER, roles: [], permissions }, [manifest]).flatMap(
    (m) => m.widgets?.map((w) => w.id) ?? [],
  );

describe('the hospital figures', () => {
  beforeEach(() => stubBrowserApis());
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it("are given to the readers the server's route names", () => {
    // StaffAccessFixtureTests keeps serverAccess.json to the server's rules: were the route's rule to change, this fails
    // until the widget and the dashboard follow it.
    const rule = ruleFor(reads, KPIS);
    expect(rule?.rules.map((anyOf) => [...anyOf].sort())).toEqual([[...KPI_READERS].sort()]);
  });

  it('are a home-page widget only for a reader of MIS, clinical or finance reports', () => {
    for (const permission of [
      'analytics.pharmacy.read',
      'analytics.pharmacy.patients.read',
      'analytics.consumables.read',
    ]) {
      expect(homeWidgets([permission]), permission).toEqual([]);
    }
    expect(homeWidgets(access.roles.FrontOffice!), 'the front office').toEqual([]);
    expect(homeWidgets(access.roles.Pharmacist!), 'the pharmacist').toEqual([]);
    for (const permission of ['analytics.mis.read', 'analytics.clinical.read', 'analytics.finance.read']) {
      expect(homeWidgets([permission]), permission).toEqual(['analytics-snapshot']);
    }
  });

  it.each(['FrontOffice', 'Pharmacist'])(
    'are not asked for on the executive dashboard of the %s, which says there are none for the role',
    async (role) => {
      const server = fakeServer(SHELL_SCREEN_ANSWERS);
      openScreen('/analytics', withRole(role));
      await screen.findByRole('heading', { name: 'Executive dashboard' }, SLOW);
      // The catalogue is asked for in the same render as the figures would be, after them, so a request for the figures
      // shows here, as itself, and not as a wait for the text below that runs out.
      await waitFor(() => expect(server.requests.map((r) => r.path)).toContain(CATALOGUE), SLOW);
      expect(server.requests.filter((r) => r.path === KPIS)).toEqual([]);
      expect(await screen.findByText('No headline figures for your role', {}, SLOW)).toBeInTheDocument();
      expect(server.requests.filter((r) => r.path === KPIS)).toEqual([]);
    },
  );

  it('are asked for on the executive dashboard of a reader of MIS reports', async () => {
    const server = fakeServer(SHELL_SCREEN_ANSWERS);
    openScreen('/analytics', withRole('MisAnalyst'));
    await screen.findByRole('heading', { name: 'Executive dashboard' }, SLOW);
    await waitFor(() => expect(server.requests.map((r) => r.path)).toContain(KPIS), SLOW);
  });
});
