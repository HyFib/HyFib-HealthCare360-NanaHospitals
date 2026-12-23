import { auth, lastUserHere, RealtimeProvider, useSession } from '@hc360/core';
import { LoadingState } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { createFileRoute, Outlet, redirect, useNavigate, useRouter } from '@tanstack/react-router';
import { useEffect } from 'react';
import { AppShell } from '@/shell/AppShell';
import { FacilityMovedNotice } from '@/shell/FacilityMovedNotice';
import { facilityChanged } from '@/shell/facilitySwitch';
import { LockScreen } from '@/shell/LockScreen';
import { RestrictedSession } from '@/shell/RestrictedSession';
import { useLockSync, useLockWhenLeft } from '@/shell/lockSync';

/** Every staff screen lives under this layout: it requires a session and renders the application frame. */
export const Route = createFileRoute('/_app')({
  beforeLoad: async ({ location }) => {
    const { status } = useSession.getState();
    const signedIn = status === 'authenticated' || (status === 'unknown' && (await auth.restore()));
    if (!signedIn) {
      // Whose screen this was, when this window knows: the sign-in page takes only that user back to it (review W-3).
      throw redirect({ to: '/login', search: { redirect: location.href, for: lastUserHere() ?? undefined } });
    }
  },
  component: AppLayout,
});

function AppLayout() {
  const status = useSession((s) => s.status);
  const user = useSession((s) => s.user);
  const locked = useSession((s) => s.locked);
  const navigate = useNavigate();
  const router = useRouter();
  const queryClient = useQueryClient();
  useLockSync();
  useLockWhenLeft();

  // Session ended elsewhere (signed out, revoked by an administrator, idle timeout on the server), or here from the
  // account menu. Once, when it ends: the screen is read then, not followed. This layout stays on screen until the
  // sign-in page is ready, and following the screen would send the sign-in page to itself again and again, each time
  // "returning" to the one before.
  useEffect(() => {
    if (status === 'anonymous') {
      // Nothing the session fetched stays for whoever signs in next on this computer (review W-3).
      queryClient.clear();
      const { pathname, href } = router.state.location;
      if (pathname !== '/login') {
        // The session is over: unsaved changes cannot be saved any more, so nothing holds the sign-in page back. The
        // screen is its user's: the sign-in page takes only them back to it (review W-3).
        void navigate({
          to: '/login',
          search: { redirect: href, for: lastUserHere() ?? undefined },
          replace: true,
          ignoreBlocker: true,
        });
      }
    }
  }, [status, navigate, router, queryClient]);

  // The session moved to another facility, here or in another of the app's windows (review W-7). What no screen shows
  // goes, to be fetched for the new facility when opened; what is on screen stays, with what was typed in it, and the user
  // is told (the window that switched has started afresh at the home screen already).
  useEffect(
    () =>
      useSession.subscribe((state, previous) => {
        if (state.user && previous.user && state.user.facilityId !== previous.user.facilityId) {
          queryClient.removeQueries({ type: 'inactive' });
          facilityChanged(state.user.facilityName);
        }
      }),
    [queryClient],
  );

  if (!user) {
    return <LoadingState label="Signing you in…" />;
  }

  // A locked session keeps its screens, as they were, behind the lock screen.
  if (user.restriction && user.restriction !== 'locked') {
    return <RestrictedSession restriction={user.restriction} />;
  }

  // No live updates reach a locked screen: the server refuses the connection until it is unlocked. When the session moves
  // to another facility, the connection opens again with the new facility's claims (review W-7), in each of the app's
  // windows, and nothing below it is mounted again.
  return (
    <RealtimeProvider
      connectionKey={user.facilityId ?? 'no-facility'}
      accessTokenFactory={() => useSession.getState().accessToken ?? ''}
      enabled={status === 'authenticated' && !locked}
    >
      <AppShell>
        <FacilityMovedNotice />
        <Outlet />
      </AppShell>
      <LockScreen />
    </RealtimeProvider>
  );
}
