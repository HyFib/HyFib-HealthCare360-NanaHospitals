import type * as Core from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { moduleManifests } from '@/lib/moduleRegistry';
import { FACILITY_ID, fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { access } from '@/test/serverRoutes';

// N4 (functional review of 4 December 2026): billing, at the lab overview's address, saw an empty "Laboratory" page,
// not the refusal the other screens show, and the page followed the lab's live updates, which the server refused and
// logged as an error. A user holding none of the permissions the menu offers the overview for is refused and follows
// nothing; a user holding any one of them has the overview, live.

const topics = vi.hoisted(() => [] as string[]);

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
  // The topics the screens follow: jsdom opens no live connection, so the follow itself is what is recorded.
  useRealtimeEvent: (topic: string | null | undefined) => {
    if (topic) {
      topics.push(topic);
    }
  },
}));

const LAB_TOPIC = `lab:${FACILITY_ID}`;
const OVERVIEW = moduleManifests.flatMap((module) => module.links).find((link) => link.to === '/lab')!;
const OVERVIEW_PERMISSIONS = [OVERVIEW.permission ?? []].flat();
const BILLING = access.roles.Billing!;

const holding = (permissions: readonly string[]) => ({
  ...STAFF_USER,
  roles: ['Custom'],
  permissions: [...permissions],
});

beforeEach(() => {
  stubBrowserApis();
  topics.length = 0;
  fakeServer({});
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the lab overview', SCREEN_TESTS, () => {
  it('refuses billing, which holds none of the permissions the menu offers it for, and follows nothing of the lab', async () => {
    expect(BILLING.filter((permission) => OVERVIEW_PERMISSIONS.includes(permission))).toEqual([]);
    openScreen('/lab', holding(BILLING));

    expect(await screen.findByText("You don't have access to the laboratory", {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByText(/^Today at a glance/)).not.toBeInTheDocument();
    expect(topics).not.toContain(LAB_TOPIC);
  });

  it.each(OVERVIEW_PERMISSIONS)('opens, live, for a user holding only %s', async (permission) => {
    openScreen('/lab', holding([permission]));

    expect(await screen.findByText(/^Today at a glance/, {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByText(/don't have access/)).not.toBeInTheDocument();
    expect(topics).toContain(LAB_TOPIC);
  });
});
