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
} from '@fluentui/react-components';
import { AddRegular, EditRegular, PeopleMoneyRegular } from '@fluentui/react-icons';
import { formatInr, humanize } from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { hrQueries, type MinimumWageDto } from '@/modules/hr/api';
import { HR_PERMISSIONS as P, PAYROLL_VIEWERS } from '@/modules/hr/labels';
import { MinimumWageDialog } from '@/modules/hr/MinimumWageDialog';
import { PAYROLL_NAV } from '@/modules/hr/nav';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';

export const Route = createFileRoute('/_app/hr/payroll/minimum-wages')({
  component: () => (
    <RequirePermission permission={PAYROLL_VIEWERS} what="minimum wages">
      <MinimumWagesPage />
    </RequirePermission>
  ),
});

const useStyles = makeStyles({
  right: { textAlign: 'end' },
});

const MONTH = new Intl.DateTimeFormat('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' });

function MinimumWagesPage() {
  const styles = useStyles();
  const canEdit = usePermission(P.payrollApprove);
  const wages = useQuery(hrQueries.minimumWages());
  const states = useQuery(hrQueries.professionalTax());
  const [editing, setEditing] = useState<MinimumWageDto | 'new' | null>(null);
  const rows = wages.data ?? [];

  return (
    <Page maxWidth={1300}>
      <PageHeader
        title="Minimum wages"
        subtitle="The state's minimum monthly wage per staff category, from the first of a month. A payslip is compared with the minimum of the state on the employee's salary structure; pay below it, or with no minimum to compare with, holds the payroll until a second person approves an exception."
        icon={<PeopleMoneyRegular />}
        actions={
          canEdit && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>
              Set a minimum wage
            </Button>
          )
        }
      />
      <SubNav items={PAYROLL_NAV} ariaLabel="Payroll screens" />
      {wages.isLoading && <LoadingState />}
      {wages.error && <ErrorState error={wages.error} onRetry={() => void wages.refetch()} />}
      {wages.data && rows.length === 0 && (
        <Section>
          <EmptyState
            title="No minimum wages set"
            description="Until they are, payslips cannot be compared with one and are held. Add the minimum of each state and staff category."
          />
        </Section>
      )}
      {rows.length > 0 && (
        <Section title="Minimum wages by state, category and date">
          <Table size="small" aria-label="Minimum wages">
            <TableHeader>
              <TableRow>
                <TableHeaderCell>State</TableHeaderCell>
                <TableHeaderCell>Staff category</TableHeaderCell>
                <TableHeaderCell>From</TableHeaderCell>
                <TableHeaderCell className={styles.right}>Minimum monthly wage</TableHeaderCell>
                <TableHeaderCell>Notes</TableHeaderCell>
                <TableHeaderCell style={{ width: 80 }} aria-label="Actions" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {rows.map((row) => (
                <TableRow key={`${row.stateCode}/${row.category}/${row.effectiveFrom}`}>
                  <TableCell>
                    <Text weight="semibold">{row.stateCode}</Text>
                  </TableCell>
                  <TableCell>{humanize(row.category)}</TableCell>
                  <TableCell>{MONTH.format(new Date(`${row.effectiveFrom}T00:00:00Z`))}</TableCell>
                  <TableCell className={styles.right}>
                    {row.monthlyWage > 0 ? formatInr(row.monthlyWage, { whole: true }) : 'None from then on'}
                  </TableCell>
                  <TableCell>{row.notes}</TableCell>
                  <TableCell>
                    {canEdit && (
                      <Button
                        appearance="subtle"
                        icon={<EditRegular />}
                        aria-label={`Change the minimum wage of ${row.stateCode} ${humanize(row.category)} from ${MONTH.format(new Date(`${row.effectiveFrom}T00:00:00Z`))}`}
                        onClick={() => setEditing(row)}
                      />
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Section>
      )}
      {editing && (
        <MinimumWageDialog
          row={editing === 'new' ? null : editing}
          rows={rows}
          states={states.data ?? []}
          onClose={() => setEditing(null)}
        />
      )}
    </Page>
  );
}
