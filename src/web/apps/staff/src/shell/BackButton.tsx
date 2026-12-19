import { Button, makeStyles } from '@fluentui/react-components';
import { ArrowLeftRegular } from '@fluentui/react-icons';
import { useCanGoBack, useLocation, useNavigate, useRouter } from '@tanstack/react-router';

const useStyles = makeStyles({
  // A phone has its own back gesture, and its top bar has no room to spare: at 360 px the button pushed the brand mark
  // out of the window. HC360 Desktop's window is never this narrow.
  button: {
    '@media (max-width: 480px)': { display: 'none' },
  },
  // Below 640 px the word is hidden from sight but stays in the button, so it keeps its name from it (WCAG 2.5.3).
  text: {
    '@media (max-width: 640px)': {
      position: 'absolute',
      width: '1px',
      height: '1px',
      overflow: 'hidden',
      clip: 'rect(0 0 0 0)',
      whiteSpace: 'nowrap',
    },
  },
});

/**
 * Back to the screen before this one. HC360 Desktop has no browser toolbar, and a kiosk turns Alt+Left off, so without
 * this the front desk had no way back from a screen but the navigation (Nana Hospitals' reception, December 2026). With
 * nothing to go back to in this window (the first screen after signing in, or one opened from a link), it goes home.
 * Unsaved changes still ask first: the screen's own leave guard holds the navigation.
 */
export function BackButton() {
  const router = useRouter();
  const navigate = useNavigate();
  const canGoBack = useCanGoBack();
  const { pathname } = useLocation();
  const styles = useStyles();

  if (!canGoBack && pathname === '/') {
    return null;
  }

  return (
    <Button
      className={styles.button}
      appearance="subtle"
      icon={<ArrowLeftRegular />}
      onClick={() => {
        if (canGoBack) {
          router.history.back();
        } else {
          void navigate({ to: '/' });
        }
      }}
    >
      <span className={styles.text}>Back</span>
    </Button>
  );
}
