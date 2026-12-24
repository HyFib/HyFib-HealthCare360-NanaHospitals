import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  FACILITY_ID,
  fakeServer,
  openScreen,
  paged,
  SCREEN_TESTS,
  SLOW,
  STAFF_USER,
  stubBrowserApis,
} from '@/test/appScreen';
import type { NewAccountResponse, RoleListItem } from './api';

// A new account on the hospital's live server (review of 2 December 2026, ID-2): nobody chooses or is shown its temporary
// password. The screen asks for none, and says where it goes: at once when an administrator who may approve grants adds the
// user, and once such an administrator approves the roles when someone else does.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000c${suffix}`;

const NURSE: RoleListItem = {
  id: id('004'),
  name: 'Nurse',
  description: null,
  isSystem: true,
  permissionCount: 10,
  userCount: 1,
  isActive: true,
  soleRoleHolders: 0,
  canTurnOff: true,
  version: 1,
};

let server: ReturnType<typeof fakeServer>;

const serve = (created: NewAccountResponse) => {
  server = fakeServer({
    'GET /api/v1/admin/users': paged([]),
    'GET /api/v1/admin/roles': [NURSE],
    'GET /api/v1/masters/lookups/practitioners': [],
    'GET /api/v1/masters/facilities': [{ id: FACILITY_ID, code: 'NHP', name: 'Nana Hospitals, Pune', isActive: true }],
    'POST /api/v1/admin/users': created,
  });
};

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Manages users, and may not approve grants. */
const CLERK = { ...STAFF_USER, roles: ['UserAdmin'], permissions: ['admin.users.read', 'admin.users.manage'] };

const addNurse = async (user: ReturnType<typeof userEvent.setup>, as = STAFF_USER) => {
  openScreen('/admin/users', as);
  await user.click(await screen.findByRole('button', { name: 'Add user' }, SLOW));
  const drawer = await screen.findByRole('dialog', { name: /Add user/ });
  expect(within(drawer).queryByLabelText(/Temporary password/)).not.toBeInTheDocument();
  await user.type(within(drawer).getByRole('textbox', { name: /User name/ }), 'priya.s');
  await user.type(within(drawer).getByRole('textbox', { name: /Full name/ }), 'Priya Sharma');
  await user.type(within(drawer).getByRole('textbox', { name: /Mobile/ }), '9840012345');
  await user.click(await within(drawer).findByRole('checkbox', { name: 'Nurse' }, SLOW));
  await user.click(within(drawer).getByRole('button', { name: 'Create user' }));
};

describe('a new account on the live server', SCREEN_TESTS, () => {
  it('chooses no password, and says it goes to their own number once another administrator approves', async () => {
    serve({ userId: id('100'), sentTo: ['mobile +91******2345'], sent: false, expiresAt: null, approvalId: id('900') });
    const user = userEvent.setup();
    await addNurse(user, CLERK);

    const dialog = await screen.findByRole('dialog', { name: 'Account made for Priya Sharma' }, SLOW);
    expect(within(dialog).getByText(/Once they approve, it is sent to their mobile \+91\*{6}2345/)).toBeInTheDocument();
    expect(within(dialog).getByText('Not shown to you')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Copy' })).not.toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: /Temporary password for/ })).not.toBeInTheDocument();
    await expectNoAxeViolations();

    const sent = server.requests.find((request) => request.method === 'POST');
    expect(sent?.body).toMatchObject({ userName: 'priya.s', phone: '9840012345' });
    expect(sent?.body).not.toHaveProperty('temporaryPassword');
  });

  it('says where it went when the access is given at once', async () => {
    serve({ userId: id('101'), sentTo: ['mobile +91******2345'], sent: true, expiresAt: '2026-12-04T06:30:00Z' });
    const user = userEvent.setup();
    await addNurse(user);

    const dialog = await screen.findByRole('dialog', { name: 'Account made for Priya Sharma' }, SLOW);
    expect(within(dialog).getByText(/A temporary password was sent to their mobile \+91\*{6}2345/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/another administrator/)).not.toBeInTheDocument();
  });
});
