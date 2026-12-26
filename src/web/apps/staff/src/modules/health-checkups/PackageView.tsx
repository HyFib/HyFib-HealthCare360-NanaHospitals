import { Badge, Caption1, makeStyles, MessageBar, MessageBarBody, Text, tokens } from '@fluentui/react-components';
import { formatInr } from '@hc360/core';
import { DataTable, Section, StatusBadge } from '@hc360/ui';
import { serviceCategoryLabel } from '@/modules/emr/orderCart';
import { Detail, DetailGrid } from '@/modules/hr/shared/DetailGrid';
import type { PackageDto } from './api';
import { packageAudience } from './packageText';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: '16px' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * A health package as the booking desk reads it: what it costs, who it is for and what it includes, with nothing to
 * change. Creating and editing packages is a permission of its own (healthcheck.packages.manage), whose holders get
 * PackageForm instead.
 */
export function PackageView({ pkg }: { pkg: PackageDto }) {
  const styles = useStyles();
  const items = pkg.items.toSorted((a, b) => a.sequence - b.sequence);
  return (
    <div className={styles.stack}>
      <MessageBar>
        <MessageBarBody>
          You can read this package but not change it. Ask your administrator if your work includes editing packages.
        </MessageBarBody>
      </MessageBar>
      <Section title="Package">
        <DetailGrid>
          <Detail label="Code">{pkg.code}</Detail>
          <Detail label="Price">{formatInr(pkg.price)}</Detail>
          <Detail label="For">{packageAudience(pkg)}</Detail>
          <Detail label="Status">
            <StatusBadge
              status={pkg.isActive ? 'Active' : 'Inactive'}
              tone={pkg.isActive ? 'success' : 'informative'}
              label={pkg.isActive ? 'Offered' : 'Not offered'}
            />
          </Detail>
          <Detail label="Billing">{pkg.serviceItemId ? 'Registered' : 'Not billable yet'}</Detail>
          <Detail label="Description for patients" wide>
            {pkg.description}
          </Detail>
        </DetailGrid>
      </Section>
      <Section flush title={`Tests and consultations (${items.length})`}>
        <DataTable
          ariaLabel="Tests and consultations in the package"
          rows={items}
          getRowId={(item) => item.id}
          size="small"
          columns={[
            {
              key: 'name',
              header: 'Test or consultation',
              render: (item) => (
                <span>
                  <Text weight="semibold">{item.name}</Text>
                  {item.kind === 'Investigation' && (
                    <Caption1 block className={styles.muted}>
                      {item.serviceCode}
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'type',
              header: 'Type',
              width: 140,
              render: (item) => (
                <Badge appearance="tint" color={item.kind === 'Consultation' ? 'brand' : 'informative'}>
                  {item.kind === 'Consultation' ? 'Consultation' : serviceCategoryLabel[item.category]}
                </Badge>
              ),
            },
            {
              key: 'for',
              header: 'Only for',
              width: 160,
              render: (item) => packageAudience({ ...item, maxAgeYears: null }),
            },
          ]}
          emptyTitle="No tests yet"
          emptyDescription="Nothing has been added to this package."
        />
      </Section>
    </div>
  );
}
