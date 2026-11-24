import {
  Button,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, EditRegular, ScalesRegular } from '@fluentui/react-icons';
import { formatInr } from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { hrQueries, type StatutoryRateSetDto } from '@/modules/hr/api';
import { HR_PERMISSIONS as P, PAYROLL_VIEWERS } from '@/modules/hr/labels';
import { PAYROLL_NAV } from '@/modules/hr/nav';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';
import { fractionToPercent } from '@/modules/hr/statutoryRates';
import { StatutoryRateDialog } from '@/modules/hr/StatutoryRateDialog';

export const Route = createFileRoute('/_app/hr/payroll/statutory-rates')({
  component: () => (
    <RequirePermission permission={PAYROLL_VIEWERS} what="statutory rates">
      <StatutoryRatesPage />
    </RequirePermission>
  ),
});

const useStyles = makeStyles({
  right: { textAlign: 'end' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const MONTH = new Intl.DateTimeFormat('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' });

function monthLabel(date: string) {
  return MONTH.format(new Date(`${date}T00:00:00Z`));
}

function StatutoryRatesPage() {
  const styles = useStyles();
  const canEdit = usePermission(P.payrollApprove);
  const rates = useQuery(hrQueries.statutoryRates());
  const [editing, setEditing] = useState<StatutoryRateSetDto | 'new' | null>(null);
  const data = rates.data;

  const rows = data ? [data.default, ...data.changes] : [];

  return (
    <Page maxWidth={1300}>
      <PageHeader
        title="PF and ESI rates"
        subtitle="Rates and wage ceilings of provident fund, ESI, EPS and EDLI. A notified change applies from the first of a month; payroll uses the set in force for each month."
        icon={<ScalesRegular />}
        actions={
          canEdit &&
          data && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>
              Add a notified change
            </Button>
          )
        }
      />
      <SubNav items={PAYROLL_NAV} ariaLabel="Payroll screens" />
      {rates.isLoading && <LoadingState />}
      {rates.error && <ErrorState error={rates.error} onRetry={() => void rates.refetch()} />}
      {data && (
        <Section
          title="Rates in force by date"
          description="The first row is today's values, in force until a change is saved."
        >
          {rows.length === 0 ? (
            <EmptyState title="No rates" description="Add the first notified change." />
          ) : (
            <Table size="small" aria-label="PF and ESI rate sets">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>From</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>PF ceiling</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>PF employee / employer</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>ESI ceiling (disability)</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>ESI employee / employer</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>EPS / EDLI ceiling</TableHeaderCell>
                  <TableHeaderCell className={styles.right}>EPS rate</TableHeaderCell>
                  <TableHeaderCell>Notes</TableHeaderCell>
                  <TableHeaderCell style={{ width: 80 }} aria-label="Actions" />
                </TableRow>
              </TableHeader>
              <TableBody>
                {rows.map((set, index) => (
                  <TableRow key={set.effectiveFrom}>
                    <TableCell>
                      <Text weight="semibold">{monthLabel(set.effectiveFrom)}</Text>
                      {index === 0 && <div className={styles.muted}>Default</div>}
                    </TableCell>
                    <TableCell className={styles.right}>{formatInr(set.pfWageCeiling, { whole: true })}</TableCell>
                    <TableCell className={styles.right}>
                      {fractionToPercent(set.pfEmployeeRate)}% / {fractionToPercent(set.pfEmployerRate)}%
                    </TableCell>
                    <TableCell className={styles.right}>
                      {formatInr(set.esiWageCeiling, { whole: true })} (
                      {formatInr(set.esiDisabilityWageCeiling, { whole: true })})
                    </TableCell>
                    <TableCell className={styles.right}>
                      {fractionToPercent(set.esiEmployeeRate)}% / {fractionToPercent(set.esiEmployerRate)}%
                    </TableCell>
                    <TableCell className={styles.right}>
                      {formatInr(set.epsWageCeiling, { whole: true })} /{' '}
                      {formatInr(set.edliWageCeiling, { whole: true })}
                    </TableCell>
                    <TableCell className={styles.right}>{fractionToPercent(set.epsRate)}%</TableCell>
                    <TableCell>{set.notes}</TableCell>
                    <TableCell>
                      {canEdit && index > 0 && (
                        <Button
                          appearance="subtle"
                          icon={<EditRegular />}
                          aria-label={`Edit the rates from ${monthLabel(set.effectiveFrom)}`}
                          onClick={() => setEditing(set)}
                        />
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </Section>
      )}
      {data && editing && (
        <StatutoryRateDialog
          set={editing === 'new' ? null : editing}
          defaults={data.default}
          changes={data.changes}
          onClose={() => setEditing(null)}
        />
      )}
    </Page>
  );
}
