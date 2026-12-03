import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { useNavigate, useRouterState } from '@tanstack/react-router';
import { useEffect, useRef } from 'react';
import { forgetFacilityMoved, useFacilityMoved } from './facilitySwitch';

/**
 * Tells the user of a window whose session moved to another facility in another window that it now works there, while
 * its screen, opened in the previous facility, stays as it was (review W-7). Going to the home screen asks first about
 * anything not saved (the leave guard), and the notice goes once the window has left the screen.
 */
export function FacilityMovedNotice() {
  const movedTo = useFacilityMoved((s) => s.movedTo);
  const navigate = useNavigate();
  const path = useRouterState({ select: (state) => state.location.pathname });
  const shownOn = useRef<string | null>(null);

  useEffect(() => {
    if (!movedTo) {
      shownOn.current = null;
    } else if (shownOn.current === null) {
      shownOn.current = path;
    } else if (shownOn.current !== path) {
      forgetFacilityMoved();
    }
  }, [movedTo, path]);

  if (!movedTo) {
    return null;
  }
  return (
    <MessageBar intent="warning" politeness="assertive">
      <MessageBarBody>
        <MessageBarTitle>Now working in {movedTo}</MessageBarTitle>
        The facility was changed to {movedTo} in another HC360 window. Anything you save on this screen is now recorded
        in {movedTo}. Go to the home screen to start again there.
      </MessageBarBody>
      <MessageBarActions>
        <Button onClick={() => void navigate({ to: '/' })}>Go to the home screen</Button>
        <Button appearance="subtle" onClick={forgetFacilityMoved}>
          Dismiss
        </Button>
      </MessageBarActions>
    </MessageBar>
  );
}
