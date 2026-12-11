import type * as Core from '@hc360/core';
import { hasPermission } from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { moduleManifests } from '@/lib/moduleRegistry';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as LAB_ANSWERS } from '@/test/roleAccess/lab';
import { access, reads, ruleFor } from '@/test/serverRoutes';

// Who the lab's screens offer what, as the server allows it:
//
// - a walk-in order is registered by the lab counter (`lab.orders.create`, server `LabOrderEndpoints`). A nurse collects
//   samples but registers no order: collection does not offer it, and the order form, at its address, is refused
//   before it is filled in rather than when the server refuses to place it;
// - the critical call register lists the radiology and cardiology critical calls too, and the server lets their readers
//   read it: its menu link asks for what the server asks for.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const as = (role: string) => ({ ...STAFF_USER, roles: [role], permissions: [...access.roles[role]!] });
const NURSE = as('Nurse');
const LAB_TECHNICIAN = as('LabTechnician');

beforeEach(() => {
  stubBrowserApis();
  fakeServer(LAB_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('registering a walk-in lab order', SCREEN_TESTS, () => {
  it('is not offered to a nurse at sample collection, who collects but does not register orders', async () => {
    expect(NURSE.permissions).toContain('lab.samples.collect');
    expect(NURSE.permissions).not.toContain('lab.orders.create');
    openScreen('/lab/collection', NURSE);

    expect(await screen.findByRole('heading', { name: 'Sample collection' }, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New walk-in order' })).not.toBeInTheDocument();
  });

  it('is offered to the lab counter at sample collection', async () => {
    openScreen('/lab/collection', LAB_TECHNICIAN);

    expect(await screen.findByRole('button', { name: 'New walk-in order' }, SLOW)).toBeInTheDocument();
  });

  it('refuses the order form to a nurse at its address, before anything is filled in', async () => {
    openScreen('/lab/orders/new', NURSE);

    expect(await screen.findByText("You don't have access to lab order registration", {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'New lab order' })).toBeInTheDocument();
    expect(screen.queryByText(/^Walk-in and outside-referral patients\./)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Place order/ })).not.toBeInTheDocument();
  });

  it('opens the order form for the lab counter', async () => {
    openScreen('/lab/orders/new', LAB_TECHNICIAN);

    expect(
      await screen.findByText(/^Walk-in and outside-referral patients\. Type a test and press Enter/, {}, SLOW),
    ).toBeInTheDocument();
    expect(screen.queryByText(/don't have access/)).not.toBeInTheDocument();
  });
});

describe('the critical call register', SCREEN_TESTS, () => {
  const link = moduleManifests.flatMap((m) => m.links).find((l) => l.to === '/lab/critical-calls')!;
  const linkPermissions = [link.permission ?? []].flat();

  it('is offered by the menu to whoever the server lets read it', () => {
    const rule = ruleFor(reads, '/api/v1/lab/critical-calls');
    expect(rule?.rules).toHaveLength(1);
    expect([...linkPermissions].sort()).toEqual([...rule!.rules[0]!].sort());
  });

  it.each(['Radiologist', 'Cardiologist', 'Pathologist', 'Nurse'])(
    'is in the menu of the %s, whose critical calls it lists',
    (role) => {
      expect(hasPermission(as(role), linkPermissions)).toBe(true);
    },
  );

  it('opens for a radiologist, who holds no lab permission', async () => {
    const radiologist = as('Radiologist');
    expect(radiologist.permissions.filter((p) => p.startsWith('lab.'))).toEqual([]);
    openScreen('/lab/critical-calls', radiologist);

    expect(await screen.findByRole('table', { name: 'Critical call register' }, SLOW)).toBeInTheDocument();
    expect(screen.queryByText(/don't have access/)).not.toBeInTheDocument();
  });
});
