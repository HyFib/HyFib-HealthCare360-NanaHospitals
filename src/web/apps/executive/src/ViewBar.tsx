import { Button, Caption1, Field, makeStyles, Select, Text, tokens, Tooltip } from '@fluentui/react-components';
import { ArrowClockwiseRegular } from '@fluentui/react-icons';
import { useSession } from '@hc360/core';
import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { executiveQueries, facilityChoices } from '@/lib/api';

const useStyles = makeStyles({
  covers: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '8px' },
  filters: { display: 'flex', flexWrap: 'wrap', gap: '12px', alignItems: 'end' },
  filter: { minWidth: '200px', flex: '1 1 200px', maxWidth: '320px' },
  fresh: { color: tokens.colorNeutralForeground3 },
});

/** The top of a part of the dashboard: what its figures cover, a way to read them again, its filters, and how new they are. */
export function ViewBar({
  covers,
  refreshing,
  onRefresh,
  fresh,
  children,
}: {
  covers: ReactNode;
  refreshing: boolean;
  onRefresh: () => void;
  /** Said to a screen reader when it changes; empty while nothing has been read. */
  fresh: string;
  children: ReactNode;
}) {
  const styles = useStyles();
  return (
    <>
      <div className={styles.covers}>
        <Text>{covers}</Text>
        <Tooltip content="Read the figures again" relationship="label">
          <Button icon={<ArrowClockwiseRegular />} disabled={refreshing} onClick={onRefresh} />
        </Tooltip>
      </div>
      <div className={styles.filters}>{children}</div>
      <Caption1 className={styles.fresh} aria-live="polite">
        {fresh || ' '}
      </Caption1>
    </>
  );
}

/** One filter of a `ViewBar` that is a list to choose from. */
export function FilterSelect({
  label,
  value,
  choices,
  onChange,
}: {
  label: string;
  value: string;
  choices: readonly { value: string; label: string }[];
  onChange: (value: string) => void;
}) {
  const styles = useStyles();
  return (
    <Field label={label} className={styles.filter}>
      <Select value={value} onChange={(_, d) => onChange(d.value)}>
        {choices.map((c) => (
          <option key={c.value} value={c.value}>
            {c.label}
          </option>
        ))}
      </Select>
    </Field>
  );
}

/** The facility whose figures show: nothing to choose, and nothing shown, when the person may see one. */
export function FacilityFilter({ value, onChange }: { value: string | undefined; onChange: (value: string) => void }) {
  const own = useSession((s) => s.user?.facilityId);
  const facilities = useQuery(executiveQueries.facilities());
  const choices = facilityChoices(facilities.data);
  return choices.length > 1 ? (
    <FilterSelect
      label="Facility"
      value={value ?? facilities.data?.currentFacilityId ?? own ?? ''}
      choices={choices}
      onChange={onChange}
    />
  ) : null;
}
