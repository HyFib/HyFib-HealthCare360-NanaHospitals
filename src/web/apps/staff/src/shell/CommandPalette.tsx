import {
  Caption1,
  Dialog,
  DialogSurface,
  Input,
  makeStyles,
  mergeClasses,
  Spinner,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowRightRegular, PersonRegular, SearchRegular } from '@fluentui/react-icons';
import { useDebouncedValue, useSession, type PagedResult } from '@hc360/core';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useId, useMemo, useState, type KeyboardEvent } from 'react';
import { api } from '@/lib/api';
import { useFeatureSwitches } from '@/lib/features';
import { moduleManifests } from '@/lib/moduleRegistry';
import { visibleModules, type NavLink } from '@/lib/modules';
import { usePermission } from '@/lib/permissions';
import type { PatientListItem } from '@/modules/patients/api';

interface PaletteItem {
  id: string;
  kind: 'screen' | 'patient';
  title: string;
  subtitle: string;
  to: string;
}

const useStyles = makeStyles({
  surface: {
    padding: 0,
    maxWidth: '640px',
    width: 'calc(100vw - 32px)',
    overflow: 'hidden',
    alignSelf: 'flex-start',
    marginTop: '10vh',
  },
  input: {
    width: '100%',
    border: 'none',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: 0,
    padding: '8px 12px',
  },
  list: { maxHeight: '60vh', overflowY: 'auto', padding: '6px', margin: 0, listStyle: 'none' },
  group: { padding: '8px 10px 4px', color: tokens.colorNeutralForeground3 },
  option: {
    display: 'flex',
    alignItems: 'center',
    gap: '12px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    cursor: 'pointer',
  },
  // The selected background takes the selected text colours: in the high-contrast theme that background is the
  // highlight colour (cyan), on which the usual white text cannot be read.
  active: { backgroundColor: tokens.colorNeutralBackground1Selected, color: tokens.colorNeutralForeground1Selected },
  optionText: { display: 'flex', flexDirection: 'column', flex: 1, minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  activeMuted: { color: tokens.colorNeutralForeground3Selected },
  footer: {
    display: 'flex',
    gap: '16px',
    padding: '8px 14px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground3,
  },
  empty: { padding: '24px', textAlign: 'center', color: tokens.colorNeutralForeground3 },
  note: {
    margin: 0,
    padding: '8px 14px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground2,
  },
});

/** What the box says to someone whose role may not search patients, naming the permission as Administration › Roles
 * shows it. */
const NO_PATIENT_SEARCH =
  'Your role cannot search patients, so no patient was looked for. Ask your administrator to add "Search and view patient demographics" to your role.';

function matches(link: NavLink & { module: string }, term: string): boolean {
  const haystack = [link.label, link.module, ...(link.keywords ?? [])].join(' ').toLowerCase();
  return term
    .toLowerCase()
    .split(/\s+/)
    .filter(Boolean)
    .every((word) => haystack.includes(word));
}

/**
 * Ctrl+K: jump to any screen the user may open, or find a patient by UHID, mobile number, ABHA number or name
 * (SRS UX-03: any record within 3 keystrokes).
 */
export function CommandPalette({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const styles = useStyles();
  const navigate = useNavigate();
  const user = useSession((s) => s.user);
  const features = useFeatureSwitches();
  const canSearchPatients = usePermission('patients.read');
  const [term, setTerm] = useState('');
  const [active, setActive] = useState(0);
  const debounced = useDebouncedValue(term.trim(), 250);
  const listId = useId();

  const screens = useMemo(
    () =>
      visibleModules(user, moduleManifests, features).flatMap((module) =>
        [...module.links, ...(module.quickActions ?? [])].map((link) => ({ ...link, module: module.title })),
      ),
    [user, features],
  );

  const patients = useQuery({
    queryKey: ['palette', 'patients', debounced],
    queryFn: ({ signal }) =>
      api.get<PagedResult<PatientListItem>>('/api/v1/patients', { query: { search: debounced, pageSize: 6 }, signal }),
    enabled: open && canSearchPatients && debounced.length >= 3,
    staleTime: 10_000,
  });

  const items = useMemo<PaletteItem[]>(() => {
    const screenItems = screens
      .filter((link) => !term.trim() || matches(link, term.trim()))
      .slice(0, term.trim() ? 8 : 6)
      .map((link) => ({
        id: `screen:${link.to}:${link.label}`,
        kind: 'screen' as const,
        title: link.label,
        subtitle: link.module,
        to: link.to,
      }));
    const patientItems = (patients.data?.items ?? []).map((p) => ({
      id: `patient:${p.id}`,
      kind: 'patient' as const,
      title: p.fullName,
      subtitle: [p.uhid, p.age && `${p.age} ${p.gender.charAt(0)}`, p.phoneMasked].filter(Boolean).join(' · '),
      to: `/patients/${p.id}`,
    }));
    return [...patientItems, ...screenItems];
  }, [screens, term, patients.data]);

  const close = () => {
    onOpenChange(false);
    setTerm('');
    setActive(0);
  };

  const go = (item: PaletteItem | undefined) => {
    if (!item) {
      return;
    }
    close();
    void navigate({ href: item.to });
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      setActive((index) => Math.min(index + 1, items.length - 1));
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      setActive((index) => Math.max(index - 1, 0));
    } else if (event.key === 'Enter') {
      event.preventDefault();
      go(items[active]);
    }
  };

  // Someone whose role may not search the patient register still types names into the box. Say that no patient was
  // looked for, rather than "No matches", which reads as "this patient is not registered".
  const patientSearchRefused = !canSearchPatients && debounced.length >= 3;
  const optionId = (index: number) => `${listId}-option-${index}`;
  const firstScreen = items.findIndex((item) => item.kind === 'screen');

  return (
    <Dialog open={open} onOpenChange={(_, data) => (data.open ? onOpenChange(true) : close())}>
      <DialogSurface className={styles.surface} aria-label="Search">
        <Input
          className={styles.input}
          size="large"
          appearance="underline"
          placeholder={
            canSearchPatients
              ? 'Search patients by UHID, mobile, ABHA or name, or jump to a screen'
              : 'Jump to a screen'
          }
          contentBefore={<SearchRegular />}
          contentAfter={patients.isFetching ? <Spinner size="tiny" aria-hidden /> : undefined}
          value={term}
          onChange={(_, data) => {
            setTerm(data.value);
            setActive(0);
          }}
          onKeyDown={onKeyDown}
          autoFocus
          input={{
            role: 'combobox',
            // Collapsed while there is nothing to choose: the list then is not shown at all.
            'aria-expanded': items.length > 0,
            'aria-controls': items.length > 0 ? listId : undefined,
            'aria-activedescendant': items[active] ? optionId(active) : undefined,
            'aria-autocomplete': 'list',
          }}
        />
        {/* With nothing to choose there is no list, only a status: a listbox must hold options (WCAG 1.3.1). */}
        {items.length === 0 ? (
          <p className={styles.empty} role="status">
            {debounced.length >= 3 && patients.isFetching
              ? 'Searching…'
              : patientSearchRefused
                ? NO_PATIENT_SEARCH
                : 'No matches. Try a UHID, a 10-digit mobile number, an ABHA number or part of a name.'}
          </p>
        ) : (
          <ul className={styles.list} id={listId} role="listbox" aria-label="Results">
            {items.map((item, index) => (
              <li key={item.id} role="presentation">
                {index === 0 && item.kind === 'patient' && (
                  <Caption1 as="p" className={styles.group}>
                    Patients
                  </Caption1>
                )}
                {index === firstScreen && (
                  <Caption1 as="p" className={styles.group}>
                    Screens
                  </Caption1>
                )}
                <div
                  id={optionId(index)}
                  role="option"
                  aria-selected={index === active}
                  className={mergeClasses(styles.option, index === active && styles.active)}
                  onMouseEnter={() => setActive(index)}
                  onClick={() => go(item)}
                >
                  {item.kind === 'patient' ? <PersonRegular fontSize={20} /> : <ArrowRightRegular fontSize={20} />}
                  <span className={styles.optionText}>
                    <Text truncate wrap={false}>
                      {item.title}
                    </Text>
                    <Caption1
                      className={mergeClasses(styles.muted, index === active && styles.activeMuted)}
                      truncate
                      wrap={false}
                    >
                      {item.subtitle}
                    </Caption1>
                  </span>
                </div>
              </li>
            ))}
          </ul>
        )}
        {/* Screens matched, but no patient was looked for: say why, or "no patient" reads as "none exists". */}
        {items.length > 0 && patientSearchRefused && (
          <p className={styles.note} role="status">
            {NO_PATIENT_SEARCH}
          </p>
        )}
        <div className={styles.footer}>
          <Caption1>↑ ↓ to move</Caption1>
          <Caption1>Enter to open</Caption1>
          <Caption1>Esc to close</Caption1>
        </div>
      </DialogSurface>
    </Dialog>
  );
}
