import type * as Core from '@hc360/core';
import { auth, type AuthResult, type AuthUser } from '@hc360/core';
import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SHELL_SCREEN_ANSWERS } from './accessibility/fixtures/shell';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from './appScreen';

// The screen a session ended on is its user's: the sign-in page takes only them back to it (review W-3). Anyone else who
// signs in on the computer goes to the home screen, not to the previous user's patient, whose chart would then be fetched,
// and recorded, as theirs.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const NEXT_USER: AuthUser = {
  ...STAFF_USER,
  id: '0192a000-0000-7000-8000-0000000000a2',
  userName: 'ravi.kumar',
  displayName: 'Ravi Kumar',
};

function signedIn(user: AuthUser): AuthResult {
  return { accessToken: `token-${user.userName}`, expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(), user };
}

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  sessionStorage.clear();
  localStorage.clear();
});

/** Signs in on the sign-in page on screen, as the server answers for `user`. */
async function signInAs(user: AuthUser) {
  await userEvent.type(await screen.findByLabelText(/User name/, {}, SLOW), user.userName);
  await userEvent.type(screen.getByLabelText(/Password/), 'Morning rounds at seven');
  await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('the screen a session ended on', SCREEN_TESTS, () => {
  it('is given to the sign-in page with whose it was', async () => {
    fakeServer(SHELL_SCREEN_ANSWERS);
    const { router } = openScreen('/patients');
    expect(await screen.findByText('NH26000123', {}, SLOW)).toBeInTheDocument();

    // The server ended the session (it expired, or an administrator ended it): the sign-in page shows.
    act(() => auth.ended());

    await waitFor(() => expect(router.state.location.pathname).toBe('/login'), SLOW);
    expect(router.state.location.search).toEqual({ redirect: '/patients', for: STAFF_USER.id });
  });

  it('is not where someone else goes once they sign in', async () => {
    fakeServer({ ...SHELL_SCREEN_ANSWERS, 'POST /api/v1/auth/login': signedIn(NEXT_USER) });
    const { router } = openScreen(`/login?redirect=%2Fpatients&for=${STAFF_USER.id}`, null);

    await signInAs(NEXT_USER);

    await waitFor(() => expect(router.state.location.pathname).toBe('/'), SLOW);
  });

  it('is where its own user goes back to once they sign in again', async () => {
    fakeServer({ ...SHELL_SCREEN_ANSWERS, 'POST /api/v1/auth/login': signedIn(STAFF_USER) });
    const { router } = openScreen(`/login?redirect=%2Fpatients&for=${STAFF_USER.id}`, null);

    await signInAs(STAFF_USER);

    await waitFor(() => expect(router.state.location.pathname).toBe('/patients'), SLOW);
  });
});
