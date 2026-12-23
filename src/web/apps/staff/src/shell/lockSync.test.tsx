import { auth, markActivity, useIdle, useSession, type AuthUser } from '@hc360/core';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

// HC360 Desktop's side of the bridge, there before the app's modules look for it.
const desktop = vi.hoisted(() => {
  let listener: ((event: MessageEvent) => void) | undefined;
  window.chrome = {
    webview: {
      postMessage: () => undefined,
      addEventListener: (_type, added) => {
        listener = added;
      },
    },
  };
  return {
    say: (name: string) => listener?.({ data: { type: 'event', name, payload: null } } as MessageEvent),
  };
});
import { idleLockMinutes, useLockSync, useLockWhenLeft } from './lockSync';
import { LockedOfflineCopy } from './OfflineCopy';

const user = (restriction: AuthUser['restriction'] = null): AuthUser => ({
  id: 'u1',
  userName: 'asha',
  displayName: 'Asha Rao',
  type: 'staff',
  facilityId: null,
  facilityName: null,
  practitionerId: null,
  patientId: null,
  roles: ['Nurse'],
  permissions: [],
  facilities: [],
  mfaEnabled: false,
  hasPin: true,
  mustChangePassword: false,
  restriction,
});

describe('idle lock', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    useSession.setState({ status: 'unknown', accessToken: null, user: null, locked: false });
  });

  it("reads the facility's lock time as the server does", () => {
    expect(idleLockMinutes(undefined)).toBe(10);
    expect(idleLockMinutes(15)).toBe(15);
    expect(idleLockMinutes('20')).toBe(20);
    expect(idleLockMinutes(0)).toBe(0);
    expect(idleLockMinutes(-5)).toBe(0);
    expect(idleLockMinutes('soon')).toBe(10);
    expect(idleLockMinutes(7.5)).toBe(10);
  });

  it('locks once after the time without use, counting use reported from any window', () => {
    vi.useFakeTimers();
    const onIdle = vi.fn();
    function Shell() {
      useIdle(10 * 60_000, onIdle);
      return null;
    }
    render(<Shell />);

    act(() => vi.advanceTimersByTime(9 * 60_000));
    // Someone works in another of the app's windows (or a video call reports use).
    act(() => markActivity());
    act(() => vi.advanceTimersByTime(9 * 60_000));
    expect(onIdle).not.toHaveBeenCalled();

    act(() => vi.advanceTimersByTime(2 * 60_000));
    expect(onIdle).toHaveBeenCalledTimes(1);
    act(() => vi.advanceTimersByTime(30 * 60_000));
    expect(onIdle).toHaveBeenCalledTimes(1);
  });

  describe('on a computer or phone that slept, which may have stopped the timer', () => {
    const touch = () => act(() => void window.dispatchEvent(new Event('touchstart')));
    const show = () => act(() => void document.dispatchEvent(new Event('visibilitychange')));
    // The clock goes on while no timer runs.
    const sleep = (minutes: number) => vi.setSystemTime(Date.now() + minutes * 60_000);
    let onIdle: ReturnType<typeof vi.fn<() => void>>;

    beforeEach(() => {
      vi.useFakeTimers();
      onIdle = vi.fn<() => void>();
      function Shell() {
        useIdle(10 * 60_000, onIdle);
        return null;
      }
      render(<Shell />);
      touch();
    });
    afterEach(() => localStorage.clear());

    it('locks as soon as the page is shown again', () => {
      sleep(9);
      show();
      expect(onIdle).not.toHaveBeenCalled();
      sleep(1);
      show();
      expect(onIdle).toHaveBeenCalledTimes(1);
    });

    it('locks at the first touch, which does not hide how long there was none, and again after another such spell', () => {
      sleep(9);
      touch();
      expect(onIdle).not.toHaveBeenCalled();
      sleep(10);
      touch();
      expect(onIdle).toHaveBeenCalledTimes(1);
      touch();
      expect(onIdle).toHaveBeenCalledTimes(1);
      sleep(10);
      touch();
      expect(onIdle).toHaveBeenCalledTimes(2);
    });

    it('does not lock a window the browser froze while another was in use', () => {
      sleep(60);
      // Kept by the other window, whose word of it has not reached this one yet.
      localStorage.setItem('hc360:last-use', String(Date.now() - 5_000));
      show();
      touch();
      expect(onIdle).not.toHaveBeenCalled();
    });
  });

  it("locks and unlocks the app's other windows with this one", async () => {
    useSession.setState({ status: 'authenticated', accessToken: 'token', user: user(), locked: false });
    const client = new QueryClient();
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    const refresh = vi.spyOn(auth, 'refresh').mockImplementation(async () => {
      useSession.getState().setAuth({ accessToken: 'unlocked-token', expiresAt: null, user: user() });
      return 'unlocked-token';
    });
    function Window() {
      useLockSync();
      return null;
    }
    render(
      <QueryClientProvider client={client}>
        <Window />
      </QueryClientProvider>,
    );
    const otherWindow = new BroadcastChannel('hc360:lock');
    const heard: unknown[] = [];
    otherWindow.onmessage = (event: MessageEvent) => heard.push(event.data);

    // Locked in another window: this one locks at once.
    otherWindow.postMessage({ userId: 'u1', locked: true });
    await waitFor(() => expect(useSession.getState().locked).toBe(true));

    // Unlocked there: this one asks the server, which unlocked the session, and asks again for its screens' data.
    otherWindow.postMessage({ userId: 'u1', locked: false });
    await waitFor(() => expect(useSession.getState().locked).toBe(false));
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(useSession.getState().accessToken).toBe('unlocked-token');
    expect(invalidate).toHaveBeenCalled();

    // Neither change came from this window, so it told the others nothing; locking here does.
    expect(heard).toEqual([]);
    act(() => useSession.getState().setLocked(true));
    await waitFor(() => expect(heard).toEqual([{ userId: 'u1', locked: true }]));
    otherWindow.close();
  });

  it("ignores another account's lock", async () => {
    useSession.setState({ status: 'authenticated', accessToken: 'token', user: user(), locked: false });
    function Window() {
      useLockSync();
      return null;
    }
    render(
      <QueryClientProvider client={new QueryClient()}>
        <Window />
      </QueryClientProvider>,
    );
    const otherWindow = new BroadcastChannel('hc360:lock');

    otherWindow.postMessage({ userId: 'someone-else', locked: true });
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(useSession.getState().locked).toBe(false);
    otherWindow.close();
  });

  it('locks when HC360 Desktop says the person left the Windows session, and only a session someone is signed in to', () => {
    function Window() {
      useLockWhenLeft();
      return null;
    }
    const { unmount } = render(<Window />);

    act(() => desktop.say('session.left'));
    expect(useSession.getState().locked).toBe(false);

    useSession.setState({ status: 'authenticated', accessToken: 'token', user: user(), locked: false });
    act(() => desktop.say('network.changed'));
    expect(useSession.getState().locked).toBe(false);

    act(() => desktop.say('session.left'));
    expect(useSession.getState().locked).toBe(true);

    unmount();
    useSession.setState({ locked: false });
    act(() => desktop.say('session.left'));
    expect(useSession.getState().locked).toBe(false);
  });

  it('closes an offline copy opened on the locked screen when the person leaves the Windows session', () => {
    const onClose = vi.fn();
    render(
      <QueryClientProvider client={new QueryClient()}>
        <LockedOfflineCopy userId="u1" onClose={onClose} />
      </QueryClientProvider>,
    );
    expect(onClose).not.toHaveBeenCalled();

    act(() => desktop.say('session.left'));
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
