import {
  Button,
  Caption1,
  Hamburger,
  makeStyles,
  NavCategory,
  NavCategoryItem,
  NavDrawer,
  NavDrawerBody,
  NavItem,
  NavSectionHeader,
  NavSubItem,
  NavSubItemGroup,
  tokens,
  Tooltip,
} from '@fluentui/react-components';
import { HomeRegular, SearchRegular } from '@fluentui/react-icons';
import { useHotkey, useIdle, useSession } from '@hc360/core';
import { Link, useLocation, useNavigate } from '@tanstack/react-router';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { useFeatureSwitches } from '@/lib/features';
import { usePublicSettings } from '@/lib/lookups';
import { moduleManifests } from '@/lib/moduleRegistry';
import { matchLink, menuModules, NAV_SECTIONS, visibleModules } from '@/lib/modules';
import { AssistantButton } from './assistant/AssistantButton';
import { BackButton } from './BackButton';
import { BrandMark } from './BrandMark';
import { CommandPalette } from './CommandPalette';
import { ConnectionIndicator, DegradedBanner, OfflineBanner, SavingPausedBanner } from './ConnectionIndicator';
import { NotificationsButton } from './NotificationsButton';
import { OfflineCopyBanner, OfflineCopyKeeper } from './OfflineCopy';
import { idleLockMinutes } from './lockSync';
import { UserMenu } from './UserMenu';

const useStyles = makeStyles({
  // One column, as wide as the window: an implicit column grows to the minimum width of what a screen holds, which
  // pushed the top bar's buttons and the page's right edge off screen. Content that cannot narrow scrolls in main.
  root: {
    display: 'grid',
    gridTemplateRows: '48px minmax(0, 1fr)',
    gridTemplateColumns: 'minmax(0, 1fr)',
    height: '100vh',
    overflow: 'hidden',
  },
  topbar: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    padding: '0 8px 0 4px',
    backgroundColor: tokens.colorNeutralBackground1,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    zIndex: 3,
  },
  brandLink: { textDecoration: 'none', color: 'inherit', display: 'inline-flex', minWidth: 0, marginRight: '8px' },
  search: {
    flex: '0 1 440px',
    justifyContent: 'flex-start',
    color: tokens.colorNeutralForeground3,
    fontWeight: tokens.fontWeightRegular,
    marginInline: 'auto',
    '@media (max-width: 640px)': { flex: '0 0 auto' },
  },
  // Below 640 px the words are hidden from sight but stay in the button, so it keeps its name from them.
  searchText: {
    flex: 1,
    textAlign: 'start',
    '@media (max-width: 640px)': {
      position: 'absolute',
      width: '1px',
      height: '1px',
      overflow: 'hidden',
      clip: 'rect(0 0 0 0)',
      whiteSpace: 'nowrap',
    },
  },
  kbd: {
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusSmall,
    padding: '0 6px',
    '@media (max-width: 640px)': { display: 'none' },
  },
  actions: { display: 'flex', alignItems: 'center', gap: '2px' },
  body: { display: 'flex', minHeight: 0 },
  nav: { height: '100%' },
  navNote: { display: 'block', padding: '4px 12px 8px', color: tokens.colorNeutralForeground3 },
  main: { flex: 1, minWidth: 0, overflowY: 'auto', display: 'flex', flexDirection: 'column', outline: 'none' },
  skip: {
    position: 'absolute',
    left: '-9999px',
    ':focus': { left: '8px', top: '8px', zIndex: 10, padding: '8px', backgroundColor: tokens.colorNeutralBackground1 },
  },
});

function useMediaQuery(query: string): boolean {
  const [matches, setMatches] = useState(() => window.matchMedia(query).matches);
  useEffect(() => {
    const media = window.matchMedia(query);
    const onChange = () => setMatches(media.matches);
    media.addEventListener('change', onChange);
    return () => media.removeEventListener('change', onChange);
  }, [query]);
  return matches;
}

/**
 * The staff application frame: Windows 11-style navigation grouped by hospital area (filtered by the user's
 * permissions), global search (Ctrl+K), connection status, notifications and the account menu.
 */
export function AppShell({ children }: { children: ReactNode }) {
  const styles = useStyles();
  const user = useSession((s) => s.user);
  const setLocked = useSession((s) => s.setLocked);
  const narrow = useMediaQuery('(max-width: 1023px)');
  const [navOpen, setNavOpen] = useState(!narrow);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const settings = usePublicSettings();
  const features = useFeatureSwitches();

  const modules = useMemo(() => menuModules(visibleModules(user, moduleManifests, features)), [user, features]);
  const current = useMemo(() => matchLink(pathname, modules), [pathname, modules]);
  const [openCategories, setOpenCategories] = useState<string[]>([]);

  // Adjust state while rendering when the inputs change (no effect round-trip): collapse the navigation on narrow
  // screens, and open the category of the screen being shown.
  const [lastNarrow, setLastNarrow] = useState(narrow);
  if (lastNarrow !== narrow) {
    setLastNarrow(narrow);
    setNavOpen(!narrow);
  }

  const currentCategory = current && current.module.links.length > 1 ? current.module.id : null;
  const [lastCategory, setLastCategory] = useState<string | null>(null);
  if (lastCategory !== currentCategory) {
    setLastCategory(currentCategory);
    if (currentCategory && !openCategories.includes(currentCategory)) {
      setOpenCategories([currentCategory]);
    }
  }

  const lockMinutes = idleLockMinutes(settings.data?.['ui.idleLockMinutes']);
  useIdle(lockMinutes * 60_000, () => setLocked(true), lockMinutes > 0);
  useHotkey('mod+k', () => setPaletteOpen(true), { allowInInputs: true });
  useHotkey('mod+shift+l', () => setLocked(true), { allowInInputs: true, overDialogs: true });

  // Administration this session cannot use (SRS SEC-08) is left out, and its place in the navigation says where it is.
  const administrationElsewhere = user?.administrationNeedsDesktop === true;
  const sections = NAV_SECTIONS.map((section) => ({
    ...section,
    modules: modules.filter((m) => m.section === section.id),
  })).filter((section) => section.modules.length > 0 || (section.id === 'admin' && administrationElsewhere));

  return (
    <div className={styles.root}>
      <a href="#main" className={styles.skip}>
        Skip to main content
      </a>
      <header className={styles.topbar}>
        <Tooltip content={navOpen ? 'Hide navigation' : 'Show navigation'} relationship="label">
          <Hamburger onClick={() => setNavOpen((open) => !open)} aria-expanded={navOpen} />
        </Tooltip>
        <BackButton />
        {/* The name starts with the words beside the logo, so voice control finds the link by what it shows (WCAG 2.5.3). */}
        <Link
          to="/"
          className={styles.brandLink}
          aria-label={`HealthCare360${!narrow && user?.facilityName ? ` ${user.facilityName}` : ''}, home`}
        >
          <BrandMark facility={user?.facilityName} compact={narrow} />
        </Link>
        <Button
          className={styles.search}
          appearance="outline"
          icon={<SearchRegular />}
          onClick={() => setPaletteOpen(true)}
          // Named by its words at every width (below 640 px they are hidden from sight, the icon alone showing), not by an
          // aria-label, so the name always holds the words on screen (WCAG 2.5.3). The shortcut is said by
          // aria-keyshortcuts, so its hint is hidden from the name.
          aria-keyshortcuts="Control+K"
        >
          <span className={styles.searchText}>Search patients or screens</span>
          <Caption1 className={styles.kbd} aria-hidden="true">
            Ctrl+K
          </Caption1>
        </Button>
        <div className={styles.actions}>
          <AssistantButton />
          <ConnectionIndicator />
          <NotificationsButton />
          <UserMenu onLock={() => setLocked(true)} />
        </div>
      </header>

      <div className={styles.body}>
        <NavDrawer
          className={styles.nav}
          open={navOpen}
          type={narrow ? 'overlay' : 'inline'}
          onOpenChange={(_, data) => setNavOpen(data.open)}
          selectedValue={current?.link.to ?? (pathname === '/' ? '/' : '')}
          selectedCategoryValue={current && current.module.links.length > 1 ? current.module.id : ''}
          openCategories={openCategories}
          // Fluent names the toggled category in categoryValue and leaves value empty, though its typings say value.
          onNavCategoryItemToggle={(_, data) => {
            const category = String(data.categoryValue || data.value);
            setOpenCategories((open) => (open.includes(category) ? open.filter((v) => v !== category) : [category]));
          }}
          onNavItemSelect={(_, data) => {
            void navigate({ href: String(data.value) });
            if (narrow) {
              setNavOpen(false);
            }
          }}
          // On a narrow screen it opens over the screen as a modal panel, which Fluent marks aria-modal: only a dialog
          // may carry that, so there it is a dialog named "Main navigation" rather than a landmark.
          role={narrow ? 'dialog' : 'navigation'}
          aria-label="Main navigation"
        >
          <NavDrawerBody>
            <NavItem value="/" icon={<HomeRegular />}>
              Home
            </NavItem>
            {sections.map((section) => (
              <div key={section.id} role="group" aria-label={section.label}>
                <NavSectionHeader>{section.label}</NavSectionHeader>
                {section.modules.map((module) => {
                  const Icon = module.icon;
                  const [only] = module.links;
                  const Badge = module.badge;
                  if (module.links.length === 1 && only) {
                    return (
                      <NavItem key={module.id} value={only.to} icon={<Icon />}>
                        {module.title}
                        {Badge && <Badge />}
                      </NavItem>
                    );
                  }
                  return (
                    <NavCategory key={module.id} value={module.id}>
                      <NavCategoryItem icon={<Icon />}>
                        {module.title}
                        {Badge && <Badge />}
                      </NavCategoryItem>
                      <NavSubItemGroup>
                        {module.links.map((link) => (
                          <NavSubItem key={link.to} value={link.to}>
                            {link.label}
                          </NavSubItem>
                        ))}
                      </NavSubItemGroup>
                    </NavCategory>
                  );
                })}
                {section.id === 'admin' && administrationElsewhere && (
                  <Caption1 className={styles.navNote}>
                    Users, roles, settings, devices, backups, integrations and the audit log open in HC360 Desktop on a
                    computer IT has enrolled.
                  </Caption1>
                )}
              </div>
            ))}
          </NavDrawerBody>
        </NavDrawer>

        <div id="main" className={styles.main} tabIndex={-1}>
          <OfflineBanner />
          <SavingPausedBanner />
          <OfflineCopyBanner />
          <OfflineCopyKeeper />
          <DegradedBanner />
          {children}
        </div>
      </div>

      <CommandPalette open={paletteOpen} onOpenChange={setPaletteOpen} />
    </div>
  );
}
