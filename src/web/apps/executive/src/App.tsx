import { Button, MessageBar, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { auth, useIdle, useSession } from '@hc360/core';
import { LoadingState, Page } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { onGatewayRefusal } from '@/lib/gateway';
import { Dashboard } from './Dashboard';
import { SignIn } from './SignIn';

const SIGNED_OUT = 'You are signed out.';
const SESSION_ENDED = 'Your session has ended. Sign in again to see the figures.';
const signedOutUnused = (minutes: number) =>
  `You were signed out after ${minutes === 1 ? 'a minute' : `${minutes} minutes`} without use.`;

/**
 * The page: the session is taken up from this address's refresh cookie when there is one, else the sign-in shows, and
 * the dashboard once signed in. When the session ends (signed out, left unused past its limit, or ended at the hospital)
 * every figure held in memory is dropped with it.
 */
export function App() {
  const status = useSession((s) => s.status);
  const user = useSession((s) => s.user);
  const idleMinutes = useSession((s) => s.idleMinutes) ?? 0;
  const queryClient = useQueryClient();
  const [notice, setNotice] = useState<string | null>(null);
  const [turnedAway, setTurnedAway] = useState(false);
  /** What to say once signed out from here; null when the session ends in any other way. */
  const signOutNotice = useRef<string | null>(null);

  // Before the session is taken up below: that is the page's first request.
  useEffect(
    () =>
      onGatewayRefusal(() => {
        queryClient.clear();
        setTurnedAway(true);
      }),
    [queryClient],
  );

  useEffect(() => {
    if (status === 'unknown') {
      void auth.restore();
    }
  }, [status]);

  useEffect(
    () =>
      useSession.subscribe((state, previous) => {
        if (state.status === 'authenticated' && previous.status !== 'authenticated') {
          setNotice(null);
        } else if (previous.status === 'authenticated' && state.status !== 'authenticated') {
          queryClient.clear();
          setNotice(signOutNotice.current ?? SESSION_ENDED);
          signOutNotice.current = null;
        }
      }),
    [queryClient],
  );

  const signOut = async (say = SIGNED_OUT) => {
    signOutNotice.current = say;
    await queryClient.cancelQueries();
    await auth.logout();
  };

  // Left open where anyone may pass, the page shows its figures no longer than the session's idle limit. The server ends
  // a session left unused as well, but only when the page next renews it, up to ten minutes later.
  useIdle(idleMinutes * 60_000, () => void signOut(signedOutUnused(idleMinutes)), status === 'authenticated');

  if (turnedAway) {
    return (
      <Notice title="Open the dashboard again" action="Open again" onAction={() => window.location.reload()}>
        Your sign-in to this address has run out. Open the dashboard again to sign in to it.
      </Notice>
    );
  }
  if (status === 'unknown') {
    return <LoadingState label="Opening the dashboard…" />;
  }
  if (status !== 'authenticated' || !user) {
    return <SignIn notice={notice} />;
  }
  // The server never gives this address a session that must first change its password or set up two-step verification,
  // nor locks one; were it to, nothing could be done about it here.
  if (user.restriction) {
    return (
      <Notice title="This account cannot use the dashboard yet" action="Sign out" onAction={() => void signOut()}>
        Sign in to HC360 at the hospital first, to change your password or set up two-step verification.
      </Notice>
    );
  }
  return <Dashboard user={user} onSignOut={signOut} />;
}

/**
 * In place of the whole page: why it can show nothing, and the one thing to do about it, which has the focus, as what had
 * it before is gone.
 */
function Notice({
  title,
  action,
  onAction,
  children,
}: {
  title: string;
  action: string;
  onAction: () => void;
  children: ReactNode;
}) {
  const button = useRef<HTMLButtonElement>(null);
  useEffect(() => button.current?.focus(), []);
  return (
    <Page maxWidth={560}>
      <MessageBar intent="warning" layout="multiline" role="alert">
        <MessageBarBody>
          <MessageBarTitle>{title}</MessageBarTitle>
          {children}
        </MessageBarBody>
      </MessageBar>
      <div>
        <Button ref={button} appearance="primary" onClick={onAction}>
          {action}
        </Button>
      </div>
    </Page>
  );
}
