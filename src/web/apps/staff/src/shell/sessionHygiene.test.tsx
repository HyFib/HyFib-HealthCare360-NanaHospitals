import type * as Core from '@hc360/core';
import { closeDrafts, draftStorage, draftStorageKey, useSession, type AuthResult } from '@hc360/core';
import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SHELL_SCREEN_ANSWERS } from '@/test/accessibility/fixtures/shell';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';

// The staff app on a shared ward computer (review T5): a session the server ended leaves nothing it fetched for the next
// user (W-3); signing out asks before it removes drafts kept on this computer, and says so (W-6); a facility switch opens
// the live-update connection again, with the new facility's token, in this window and in the app's others (W-7).

/** The tokens the app's live-update connection was opened with, and the screen it was opened on, each time it was opened. */
const connections = vi.hoisted(() => [] as string[]);

/** How many times the app's frame below the connection was mounted. */
const frames = vi.hoisted(() => ({ mounted: 0 }));

vi.mock('@hc360/core', async (importOriginal) => {
  const actual = await importOriginal<typeof Core>();
  const { useEffect, useRef, useState } = await import('react');
  const { useRouterState } = await import('@tanstack/react-router');
  return {
    ...actual,
    // Opens its connection when it mounts and again when its key changes, with the token the factory gives then, as the
    // real one does.
    RealtimeProvider: ({
      children,
      accessTokenFactory,
      connectionKey,
    }: {
      children: ReactNode;
      accessTokenFactory: () => string;
      connectionKey?: string;
    }) => {
      const [tokenNow] = useState(() => accessTokenFactory);
      const path = useRouterState({ select: (state) => state.location.pathname });
      const pathNow = useRef(path);
      useEffect(() => {
        pathNow.current = path;
      });
      useEffect(() => {
        frames.mounted++;
      }, []);
      useEffect(() => {
        connections.push(`${tokenNow()} on ${pathNow.current}`);
      }, [tokenNow, connectionKey]);
      return children;
    },
  };
});

const MUMBAI = STAFF_USER.facilities[1]!;

beforeEach(() => {
  stubBrowserApis();
  connections.length = 0;
  frames.mounted = 0;
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  closeDrafts();
  localStorage.clear();
});

describe('a session the server ended', SCREEN_TESTS, () => {
  it('leaves nothing it fetched for whoever signs in next', async () => {
    fakeServer(SHELL_SCREEN_ANSWERS);
    const { queryClient } = openScreen('/patients');
    expect(await screen.findByText('NH26000123', {}, SLOW)).toBeInTheDocument();

    // It expired during an outage, or an administrator ended it: the sign-in page shows for the next user.
    act(() => useSession.getState().clear());

    expect(await screen.findByLabelText(/User name/, {}, SLOW)).toBeInTheDocument();
    const cached = JSON.stringify(
      queryClient
        .getQueryCache()
        .getAll()
        .map((query) => query.state.data),
    );
    expect(cached).not.toContain('NH26000123');
  });
});

describe('signing out', SCREEN_TESTS, () => {
  it('asks first when drafts are kept on this computer, saying that they go', async () => {
    fakeServer({ ...SHELL_SCREEN_ANSWERS, 'POST /api/v1/auth/logout': null });
    openScreen('/patients');
    expect(await screen.findByText('NH26000123', {}, SLOW)).toBeInTheDocument();
    // A form left earlier, which said its draft was kept on this computer.
    draftStorage.setItem(
      draftStorageKey(STAFF_USER.id, 'lab-order-new:no-patient'),
      JSON.stringify({ value: { notes: 'Two tubes' }, savedAt: Date.now() }),
    );

    await userEvent.click(screen.getByRole('button', { name: `Account menu for ${STAFF_USER.displayName}` }));
    await userEvent.click(await screen.findByRole('menuitem', { name: /Sign out/ }));

    const question = await screen.findByRole('alertdialog', { name: 'Sign out without saving?' });
    expect(question).toHaveTextContent('including the drafts kept for forms you left');
    expect(question).not.toHaveTextContent('A draft is kept on this computer');
    await userEvent.click(within(question).getByRole('button', { name: 'Stay' }));
    expect(useSession.getState().status).toBe('authenticated');
  });
});

describe('switching facility', SCREEN_TESTS, () => {
  it("opens the live-update connection again, with the new facility's token", async () => {
    const switched: AuthResult = {
      accessToken: 'token-mumbai',
      expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(),
      user: { ...STAFF_USER, facilityId: MUMBAI.id, facilityName: MUMBAI.name },
    };
    fakeServer({ ...SHELL_SCREEN_ANSWERS, 'POST /api/v1/auth/switch-facility': switched });
    openScreen('/patients');
    expect(await screen.findByText('NH26000123', {}, SLOW)).toBeInTheDocument();
    expect(connections).toEqual(['test-token on /patients']);

    await userEvent.click(screen.getByRole('button', { name: `Account menu for ${STAFF_USER.displayName}` }));
    await userEvent.click(await screen.findByRole('menuitemradio', { name: MUMBAI.name }));

    // Once the window has left the screen it was on (the home screen's code loads first), so that the screen is not
    // fetched again under the new facility.
    await waitFor(() => expect(useSession.getState().user?.facilityId).toBe(MUMBAI.id), SLOW);
    await waitFor(() => expect(connections).toEqual(['test-token on /patients', 'token-mumbai on /']));
  });

  it("in another of the app's windows opens this one's live-update connection again, keeping its screen and what was typed", async () => {
    const refreshed: AuthResult = {
      accessToken: 'token-mumbai',
      expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(),
      user: { ...STAFF_USER, facilityId: MUMBAI.id, facilityName: MUMBAI.name },
    };
    fakeServer({ ...SHELL_SCREEN_ANSWERS, 'POST /api/v1/auth/refresh': refreshed });
    openScreen('/patients');
    expect(await screen.findByText('NH26000123', {}, SLOW)).toBeInTheDocument();
    expect(connections).toEqual(['test-token on /patients']);
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search patients' }), 'Asha');

    // Another window of the app switched the session's facility, and says so to the others.
    const otherWindow = new BroadcastChannel('hc360:session');
    otherWindow.postMessage({ facilitySwitched: true });
    otherWindow.close();

    await waitFor(() => expect(useSession.getState().user?.facilityId).toBe(MUMBAI.id), SLOW);
    await waitFor(() => expect(connections).toEqual(['test-token on /patients', 'token-mumbai on /patients']));
    // The screen is as it was, with what was typed in it, and the user is told where the session works now.
    expect(frames.mounted).toBe(1);
    expect(screen.getByRole('searchbox', { name: 'Search patients' })).toHaveValue('Asha');
    expect(screen.getByText(`Now working in ${MUMBAI.name}`)).toBeInTheDocument();
    expect(screen.getByText(/Anything you save on this screen is now recorded in/)).toHaveTextContent(
      `Anything you save on this screen is now recorded in ${MUMBAI.name}. Go to the home screen to start again there.`,
    );
  });
});
