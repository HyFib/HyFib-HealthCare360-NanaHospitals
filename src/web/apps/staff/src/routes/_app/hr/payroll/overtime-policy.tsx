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
import { AddRegular, ClockAlarmRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime } from '@hc360/core';
import { EmptyState, ErrorState, KpiCard, LoadingState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { hrQueries, type OvertimeTermsDto } from '@/modules/hr/api';
import { HR_PERMISSIONS as P, PAYROLL_VIEWERS } from '@/modules/hr/labels';
import { PAYROLL_NAV } from '@/modules/hr/nav';
import { OvertimePolicyDialog } from '@/modules/hr/OvertimePolicyDialog';
import { KpiGrid, Stack } from '@/modules/hr/shared/layout';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';

export const Route = createFileRoute('/_app/hr/payroll/overtime-policy')({
  component: () => (
    <RequirePermission permission={PAYROLL_VIEWERS} what="the overtime terms">
      <OvertimePolicyPage />
    </RequirePermission>
  ),
});

const useStyles = makeStyles({
  right: { textAlign: 'end' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const MONTH = new Intl.DateTimeFormat('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' });
const monthLabel = (date: string) => MONTH.format(new Date(`${date}T00:00:00Z`));
const rate = (multiplier: number) => `${multiplier}× the hourly wage`;

function Terms({ terms }: { terms: OvertimeTermsDto }) {
  return (
    <KpiGrid>
      <KpiCard label="Rate" value={rate(terms.rateMultiplier)} />
      <KpiCard label="Standard hours of a month" value={`${terms.standardMonthlyHours} h`} />
      <KpiCard label="Paid in blocks of" value={`${terms.blockMinutes} min`} />
      <KpiCard label="Apply within" value={`${terms.applyWithinDays} days`} hint="of the day worked" />
    </KpiGrid>
  );
}

function OvertimePolicyPage() {
  const styles = useStyles();
  const canEdit = usePermission(P.payrollApprove);
  const policies = useQuery(hrQueries.overtimePolicies());
  const [adding, setAdding] = useState(false);
  const data = policies.data;

  return (
    <Page maxWidth={1300}>
      <PageHeader
        title="Overtime terms"
        subtitle="The rate overtime is paid at, the hours of a month the hourly wage is worked out on, the block it is paid in and how late it can be applied for. Each version applies from the first of a month."
        icon={<ClockAlarmRegular />}
        actions={
          canEdit &&
          data && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setAdding(true)}>
              Add version
            </Button>
          )
        }
      />
      <SubNav items={PAYROLL_NAV} ariaLabel="Payroll screens" />
      {policies.isLoading && <LoadingState />}
      {policies.error && <ErrorState error={policies.error} onRetry={() => void policies.refetch()} />}
      {data && (
        <Stack gap={16}>
          <Section
            title="In force today"
            description={`On ${formatDateOnly(data.today)}. The defaults apply until a version is added.`}
          >
            <Terms terms={data.inForce} />
          </Section>
          <Section title="Defaults" description="What a hospital works on before it saves any version.">
            <Terms terms={data.default} />
          </Section>
          <Section title="Versions" flush>
            {data.versions.length === 0 ? (
              <EmptyState
                title="No versions yet"
                description="The defaults are in force. Add a version to change the terms."
              />
            ) : (
              <Table size="small" aria-label="Overtime term versions">
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell>From</TableHeaderCell>
                    <TableHeaderCell className={styles.right}>Rate</TableHeaderCell>
                    <TableHeaderCell className={styles.right}>Standard hours of a month</TableHeaderCell>
                    <TableHeaderCell className={styles.right}>Block (min)</TableHeaderCell>
                    <TableHeaderCell className={styles.right}>Apply within (days)</TableHeaderCell>
                    <TableHeaderCell>Notes</TableHeaderCell>
                    <TableHeaderCell>Saved</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {[...data.versions]
                    .sort((a, b) => b.effectiveFrom.localeCompare(a.effectiveFrom))
                    .map((v) => (
                      <TableRow key={v.id}>
                        <TableCell>
                          <Text weight="semibold">{monthLabel(v.effectiveFrom)}</Text>
                        </TableCell>
                        <TableCell className={styles.right}>{rate(v.rateMultiplier)}</TableCell>
                        <TableCell className={styles.right}>{v.standardMonthlyHours}</TableCell>
                        <TableCell className={styles.right}>{v.blockMinutes}</TableCell>
                        <TableCell className={styles.right}>{v.applyWithinDays}</TableCell>
                        <TableCell>{v.notes}</TableCell>
                        <TableCell className={styles.muted}>{formatDateTime(v.createdAt)}</TableCell>
                      </TableRow>
                    ))}
                </TableBody>
              </Table>
            )}
          </Section>
        </Stack>
      )}
      {data && adding && (
        <OvertimePolicyDialog inForce={data.inForce} versions={data.versions} onClose={() => setAdding(false)} />
      )}
    </Page>
  );
}
