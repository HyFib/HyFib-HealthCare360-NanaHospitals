import { Button, makeStyles, Tab, TabList, Text, tokens } from '@fluentui/react-components';
import { DataTrendingRegular, SignOutRegular } from '@fluentui/react-icons';
import type { AuthUser } from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { executiveQueries, type ExecutiveAccess } from '@/lib/api';
import { goTo, usePlace, type View } from '@/lib/place';
import { FiguresView } from './FiguresView';
import { MonthlyView } from './MonthlyView';
import { ReportsView } from './ReportsView';

const useStyles = makeStyles({
  account: { display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const VIEWS: readonly { view: View; label: string; given: (access: ExecutiveAccess) => boolean }[] = [
  { view: 'figures', label: 'Key figures', given: (a) => a.reports },
  { view: 'reports', label: 'Reports', given: (a) => a.reports },
  { view: 'monthly', label: 'Monthly report', given: (a) => a.monthly },
];

/**
 * The executive dashboard from outside the hospital: the headline figures, the hospital's reports and its monthly report,
 * those of them that the account was given (the server refuses the others). Nothing here changes anything, or names a
 * patient.
 */
export function Dashboard({ user, onSignOut }: { user: AuthUser; onSignOut: () => Promise<void> }) {
  const styles = useStyles();
  const [signingOut, setSigningOut] = useState(false);
  const place = usePlace();
  const access = useQuery(executiveQueries.access());
  const views = VIEWS.filter((v) => access.data && v.given(access.data));
  const view = views.find((v) => v.view === place?.view)?.view ?? views[0]?.view;

  const signOut = async () => {
    setSigningOut(true);
    try {
      await onSignOut();
    } finally {
      setSigningOut(false);
    }
  };

  return (
    <Page>
      <PageHeader
        title="Executive dashboard"
        icon={<DataTrendingRegular />}
        actions={
          <span className={styles.account}>
            <Text className={styles.muted}>{user.displayName}</Text>
            <Button icon={<SignOutRegular />} disabled={signingOut} onClick={() => void signOut()}>
              Sign out
            </Button>
          </span>
        }
      />
      {views.length > 1 && (
        <TabList
          selectedValue={view}
          onTabSelect={(_, d) => goTo({ view: d.value as View })}
          aria-label="Parts of the dashboard"
        >
          {views.map((v) => (
            <Tab key={v.view} value={v.view}>
              {v.label}
            </Tab>
          ))}
        </TabList>
      )}
      {access.isLoading ? (
        <LoadingState label="Opening the dashboard…" />
      ) : access.error && !access.data ? (
        <ErrorState error={access.error} onRetry={() => void access.refetch()} title="Could not open the dashboard" />
      ) : view === 'figures' ? (
        <FiguresView />
      ) : view === 'reports' ? (
        <ReportsView reportId={place?.reportId} />
      ) : view === 'monthly' ? (
        <MonthlyView />
      ) : (
        <Section>
          <EmptyState
            title="Nothing to show for your account"
            description="Your account can sign in here, and is given neither the reports nor the monthly report. Ask the hospital's administrator."
          />
        </Section>
      )}
    </Page>
  );
}
