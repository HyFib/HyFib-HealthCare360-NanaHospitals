import {
  Avatar,
  Button,
  Caption1,
  makeStyles,
  Menu,
  MenuDivider,
  MenuGroup,
  MenuGroupHeader,
  MenuItem,
  MenuItemRadio,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  BuildingRegular,
  DarkThemeRegular,
  LockClosedRegular,
  PersonAccountsRegular,
  PrintRegular,
  SignOutRegular,
} from '@fluentui/react-icons';
import { auth, hasDrafts, humanize, isDesktop, useSession, type AuthResult } from '@hc360/core';
import { confirmLeaving, confirmSigningOut, useNotify, useThemeMode, type ThemeMode } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { flushSync } from 'react-dom';
import { api } from '@/lib/api';
import { wipeOfflineCopy } from '@/lib/offline/wipe';
import { useSystemInfo, versionText } from '@/lib/systemInfo';
import { notSwitchingFacilityHere, switchingFacilityHere } from './facilitySwitch';

const useStyles = makeStyles({
  header: { display: 'flex', flexDirection: 'column', padding: '8px 12px 6px', maxWidth: '280px' },
  muted: { color: tokens.colorNeutralForeground3 },
  trigger: { minWidth: 'auto', padding: '2px' },
  srOnly: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    overflow: 'hidden',
    clip: 'rect(0 0 0 0)',
    whiteSpace: 'nowrap',
  },
});

const THEMES: { value: ThemeMode; label: string }[] = [
  { value: 'system', label: 'Same as Windows' },
  { value: 'light', label: 'Light' },
  { value: 'dark', label: 'Dark' },
  { value: 'high-contrast', label: 'High contrast' },
];

/** The version and build the server runs, for whoever support asks. Asked for only once the menu is open. */
function RunningVersion() {
  const styles = useStyles();
  const info = useSystemInfo();
  return info.data ? <Caption1 className={styles.muted}>{`HC360 version ${versionText(info.data)}`}</Caption1> : null;
}

export function UserMenu({ onLock }: { onLock: () => void }) {
  const styles = useStyles();
  const user = useSession((s) => s.user);
  const [themeMode, setThemeMode] = useThemeMode();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const notify = useNotify();

  if (!user) {
    return null;
  }

  // Both leave the screen: unsaved changes are asked about first (SRS UX-08), not after the session has changed.
  const switchFacility = async (facilityId: string) => {
    if (!(await confirmLeaving())) {
      return;
    }
    try {
      const switched = await api.post<AuthResult>('/api/v1/auth/switch-facility', { facilityId });
      // The window starts afresh in the facility now worked in: it leaves the screen first, so nothing on it is fetched
      // again under the new facility, then drops what it fetched, and then takes up the new tokens. The live-update
      // connection opens again then, carrying the new facility's claims (review W-7), here and in the app's other windows,
      // which take up the new tokens at once and keep their screens.
      await navigate({ to: '/', ignoreBlocker: true });
      queryClient.clear();
      switchingFacilityHere();
      try {
        flushSync(() => auth.switchedFacility(switched));
      } catch (error) {
        notSwitchingFacilityHere();
        throw error;
      }
      document.getElementById('main')?.focus();
    } catch (error) {
      notify.error(error, 'Could not switch facility');
    }
  };

  // Signing out removes the user's drafts from this computer: what is not saved is asked about first, saying it goes,
  // including drafts kept from forms left earlier (review W-6).
  const signOut = async () => {
    if (!(await confirmSigningOut(hasDrafts(user.id)))) {
      return;
    }
    await wipeOfflineCopy();
    await auth.logout();
    queryClient.clear();
    await navigate({ to: '/login', search: {}, ignoreBlocker: true });
  };

  return (
    <Menu positioning="below-end" hasCheckmarks>
      <MenuTrigger disableButtonEnhancement>
        {/* Named by hidden words rather than an aria-label: the initials on screen are not in the name, so they are hidden
            from it and an aria-label would not hold the visible text (WCAG 2.5.3). */}
        <Button appearance="subtle" className={styles.trigger}>
          <Avatar name={user.displayName} size={32} color="colorful" aria-hidden="true" />
          <span className={styles.srOnly}>{`Account menu for ${user.displayName}`}</span>
        </Button>
      </MenuTrigger>
      <MenuPopover>
        <div className={styles.header}>
          <Text weight="semibold">{user.displayName}</Text>
          <Caption1 className={styles.muted}>{user.roles.map(humanize).join(', ') || user.userName}</Caption1>
          {user.facilityName && <Caption1 className={styles.muted}>{user.facilityName}</Caption1>}
          <RunningVersion />
        </div>
        <MenuDivider />
        <MenuList
          checkedValues={{ theme: [themeMode], facility: user.facilityId ? [user.facilityId] : [] }}
          onCheckedValueChange={(_, data) => {
            if (data.name === 'theme' && data.checkedItems[0]) {
              setThemeMode(data.checkedItems[0] as ThemeMode);
            }
            if (data.name === 'facility' && data.checkedItems[0] && data.checkedItems[0] !== user.facilityId) {
              void switchFacility(data.checkedItems[0]);
            }
          }}
        >
          <MenuItem icon={<PersonAccountsRegular />} onClick={() => void navigate({ to: '/account' })}>
            My account and security
          </MenuItem>
          <MenuItem icon={<LockClosedRegular />} secondaryContent="Ctrl+Shift+L" onClick={onLock}>
            Lock screen
          </MenuItem>
          {isDesktop && (
            <MenuItem icon={<PrintRegular />} onClick={() => void navigate({ to: '/workstation/printers' })}>
              Printers on this computer
            </MenuItem>
          )}
          {user.facilities.length > 1 && (
            <>
              <MenuDivider />
              <MenuGroup>
                <MenuGroupHeader>
                  <BuildingRegular /> Facility
                </MenuGroupHeader>
                {user.facilities.map((facility) => (
                  <MenuItemRadio key={facility.id} name="facility" value={facility.id}>
                    {facility.name}
                  </MenuItemRadio>
                ))}
              </MenuGroup>
            </>
          )}
          <MenuDivider />
          <MenuGroup>
            <MenuGroupHeader>
              <DarkThemeRegular /> Appearance
            </MenuGroupHeader>
            {THEMES.map((theme) => (
              <MenuItemRadio key={theme.value} name="theme" value={theme.value}>
                {theme.label}
              </MenuItemRadio>
            ))}
          </MenuGroup>
          <MenuDivider />
          <MenuItem icon={<SignOutRegular />} onClick={() => void signOut()}>
            Sign out
          </MenuItem>
        </MenuList>
      </MenuPopover>
    </Menu>
  );
}
