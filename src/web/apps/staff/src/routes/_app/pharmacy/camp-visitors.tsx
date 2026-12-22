import {
  Button,
  Caption1,
  Checkbox,
  Dialog,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  SearchBox,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { DeleteRegular, EditRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatPhone, todayIso, useSearchText } from '@hc360/core';
import {
  DataTable,
  EmptyState,
  ErrorState,
  FilterBar,
  leavesScreen,
  LoadingState,
  Page,
  PageHeader,
  sameValues,
  Section,
  useLeaveGuard,
  useNotify,
  useUnsavedChanges,
  type Leaves,
  type Place,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useRef, useState } from 'react';
import { VitalChipList } from '@/modules/emr/ChartSummary';
import { ReasonDialog } from '@/modules/emr/ui';
import { emptyVitals } from '@/modules/emr/vitals';
import { CampVisitorForm } from '@/modules/pharmacy/CampVisitorForm';
import { campKeys, campStatusLabel } from '@/modules/pharmacy/camps';
import {
  campToShow,
  campVisitorApi,
  campVisitorQueries,
  campVitalChips,
  emptyVisitor,
  formatCampAge,
  toRequest,
  toValues,
  type CampForVisitors,
  type CampVisitorDetail,
  type CampVisitorListItem,
  type VisitorValues,
} from '@/modules/pharmacy/campVisitors';

interface CampVisitorSearch {
  camp?: string;
  q?: string;
  novitals?: boolean;
  page?: number;
}

export const Route = createFileRoute('/_app/pharmacy/camp-visitors')({
  validateSearch: (s: Record<string, unknown>): CampVisitorSearch => ({
    camp: typeof s.camp === 'string' && s.camp ? s.camp : undefined,
    q: typeof s.q === 'string' && s.q ? s.q : undefined,
    novitals: s.novitals === true ? true : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
  }),
  component: CampVisitorsPage,
});

const useStyles = makeStyles({
  camp: { display: 'flex', flexWrap: 'wrap', gap: '8px 24px', alignItems: 'flex-end' },
  muted: { color: tokens.colorNeutralForeground3 },
  filters: { padding: '0 16px 12px' },
  person: { display: 'flex', flexDirection: 'column', minWidth: 0, overflowWrap: 'anywhere' },
});

/** The people seen at a medical camp: one short form per person, and those recorded so far. */
function CampVisitorsPage() {
  const styles = useStyles();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const camps = useQuery(campVisitorQueries.camps());
  const listed = camps.data ?? [];
  // Chosen once: a camp added meanwhile must not change the one people are being entered at.
  const [first, setFirst] = useState<string>();
  if (first === undefined && listed.length > 0) {
    setFirst(campToShow(listed, todayIso())?.id);
  }
  const campId = search.camp ?? first;
  const camp = useQuery({ ...campVisitorQueries.camp(campId ?? ''), enabled: Boolean(campId) });
  // A camp opened by its address may be a cancelled one, which is not listed.
  const choices = camp.data && !listed.some((c) => c.id === camp.data.id) ? [camp.data, ...listed] : listed;

  return (
    <Page>
      <PageHeader
        title="Camp visitors"
        subtitle="Everyone seen at a medical camp: name, age, phone number and vital signs."
      />
      {camps.isLoading && <LoadingState />}
      {camps.error && <ErrorState error={camps.error} onRetry={() => void camps.refetch()} />}
      {camps.data && choices.length === 0 && !search.camp && (
        <EmptyState
          title="No camps recorded yet"
          description="The pharmacy records a camp under Pharmacy, Medical camps. Its visitors are then entered here."
        />
      )}
      {campId && (
        <Section>
          <div className={styles.camp}>
            <Field label="Camp" style={{ flex: '1 1 320px', minWidth: 0 }}>
              <Select
                value={campId}
                onChange={(_, d) => void navigate({ search: { camp: d.value } })}
                disabled={camps.isLoading}
              >
                {choices.map((c) => (
                  <option key={c.id} value={c.id}>
                    {`${formatDateOnly(c.campDate)}, ${c.name}${c.status === 'Open' ? '' : ` (${campStatusLabel[c.status].toLowerCase()})`}`}
                  </option>
                ))}
              </Select>
            </Field>
            {camp.data && (
              <Text>
                <Text weight="semibold">{camp.data.peopleRecorded}</Text> recorded
                {camp.data.withoutVitals > 0 && `, ${camp.data.withoutVitals} without vital signs`}
              </Text>
            )}
          </div>
          {camp.data && (
            <Caption1 block className={styles.muted} style={{ marginTop: 6 }}>
              {[camp.data.number, camp.data.place, camp.data.doctorName].filter(Boolean).join(' · ')}
            </Caption1>
          )}
        </Section>
      )}
      {camp.error && <ErrorState error={camp.error} onRetry={() => void camp.refetch()} />}
      {camp.data && (
        <>
          {/* Keyed by the camp: a person half typed belongs to the camp they were typed at. */}
          <NewVisitor key={camp.data.id} camp={camp.data} />
          <Recorded camp={camp.data} />
        </>
      )}
    </Page>
  );
}

const campOf = (place: Place) => (place.search as CampVisitorSearch | undefined)?.camp;

const leavesCamp: Leaves = (current, next) => leavesScreen(current, next) || campOf(current) !== campOf(next);

function useVisitorsChanged() {
  const queryClient = useQueryClient();
  return () => void queryClient.invalidateQueries({ queryKey: campKeys.all });
}

/** The next person. The form empties once they are saved, and the name takes the focus again. */
function NewVisitor({ camp }: { camp: CampForVisitors }) {
  const changed = useVisitorsChanged();
  const nameRef = useRef<HTMLInputElement>(null);
  const [values, setValues] = useState<VisitorValues>(emptyVisitor);
  const [last, setLast] = useState<{ serialNumber: number; name: string; critical: string[] } | null>(null);
  const save = useMutation({
    mutationFn: (confirmed: boolean) =>
      campVisitorApi.record(camp.id, toRequest(values.person, values.vitals, { confirmedNotRepeated: confirmed })),
    onSuccess: (saved) => {
      setLast({
        serialNumber: saved.serialNumber,
        name: values.person.name.trim(),
        critical: saved.flags.filter((f) => f.severity === 'Critical').map((f) => f.message),
      });
      // The thermometer's unit and when the glucose is taken stay as they are for the whole camp.
      setValues({
        person: emptyVisitor.person,
        vitals: {
          ...emptyVitals,
          temperatureUnit: values.vitals.temperatureUnit,
          glucoseTiming: values.vitals.glucoseTiming,
        },
      });
      changed();
      nameRef.current?.focus();
    },
  });
  const dirty = !sameValues(
    {
      ...values,
      vitals: {
        ...values.vitals,
        temperatureUnit: emptyVitals.temperatureUnit,
        glucoseTiming: emptyVitals.glucoseTiming,
      },
    },
    emptyVisitor,
  );
  // Another camp has a form of its own, so choosing one asks first too.
  useLeaveGuard({ dirty, busy: save.isPending, leaves: leavesCamp });

  if (camp.status !== 'Open') {
    return (
      <MessageBar intent="info">
        <MessageBarBody>
          This camp is {campStatusLabel[camp.status].toLowerCase()}, so nobody is added to it. A person&apos;s details
          can still be corrected.
        </MessageBarBody>
      </MessageBar>
    );
  }

  return (
    <Section title="Next person">
      {last && (
        <MessageBar
          intent={last.critical.length > 0 ? 'error' : 'success'}
          layout="multiline"
          style={{ marginBottom: 12 }}
        >
          <MessageBarBody>
            <MessageBarTitle>
              Saved No. {last.serialNumber}, {last.name}.
            </MessageBarTitle>
            {last.critical.length > 0 && ` ${last.critical.join('; ')}. Show the camp doctor now.`}
          </MessageBarBody>
        </MessageBar>
      )}
      <CampVisitorForm
        values={values}
        onChange={(next) => {
          setValues(next);
          if (save.error) save.reset();
        }}
        onSave={(confirmed) => save.mutate(confirmed)}
        busy={save.isPending}
        error={save.error}
        saveLabel="Save and next person"
        nameRef={nameRef}
        autoFocus
      />
    </Section>
  );
}

function Recorded({ camp }: { camp: CampForVisitors }) {
  const styles = useStyles();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const [term, setTerm] = useSearchText(search.q, (text) =>
    navigate({ search: (prev) => ({ ...prev, q: text, page: undefined }), replace: true }),
  );
  const [editing, setEditing] = useState<string | null>(null);
  const visitors = useQuery(
    campVisitorQueries.list(camp.id, { search: search.q, withoutVitals: search.novitals, page: search.page }),
  );

  return (
    <Section title="People recorded" flush>
      <div className={styles.filters}>
        <FilterBar>
          <Field label="Name, phone number or No." style={{ flex: '1 1 260px' }}>
            <SearchBox value={term} onChange={(_, d) => setTerm(d.value)} />
          </Field>
          <Checkbox
            label="Without vital signs"
            checked={search.novitals ?? false}
            onChange={(_, d) =>
              void navigate({
                search: (prev) => ({ ...prev, novitals: d.checked === true || undefined, page: undefined }),
              })
            }
          />
        </FilterBar>
      </div>
      <DataTable<CampVisitorListItem>
        ariaLabel="People recorded at the camp"
        rows={visitors.data?.items}
        loading={visitors.isLoading}
        error={visitors.error}
        onRetry={() => void visitors.refetch()}
        getRowId={(v) => v.id}
        onRowClick={(v) => setEditing(v.id)}
        size="small"
        columns={[
          { key: 'no', header: 'No.', width: 56, render: (v) => v.serialNumber },
          {
            key: 'person',
            header: 'Person',
            wrap: true,
            minWidth: 160,
            render: (v) => (
              <span className={styles.person}>
                <Text weight="semibold">{v.name}</Text>
                <Caption1 className={styles.muted}>
                  {formatCampAge(v)}, {v.phone ? formatPhone(v.phone) : 'no phone'}
                </Caption1>
              </span>
            ),
          },
          {
            key: 'vitals',
            header: 'Vital signs',
            wrap: true,
            minWidth: 320,
            render: (v) =>
              v.hasVitals ? (
                <VitalChipList chips={campVitalChips(v)} />
              ) : (
                <Caption1 className={styles.muted}>Not taken yet</Caption1>
              ),
          },
        ]}
        rowActions={(v) => (
          <Button
            size="small"
            appearance="subtle"
            icon={<EditRegular />}
            aria-label={`Edit No. ${v.serialNumber}`}
            onClick={() => setEditing(v.id)}
          />
        )}
        emptyTitle={search.q || search.novitals ? 'Nobody matches' : 'Nobody recorded yet'}
        emptyDescription={
          search.q || search.novitals ? 'Change the search or untick the filter.' : 'Enter the first person above.'
        }
        page={search.page ?? 1}
        pageSize={25}
        totalCount={visitors.data?.totalCount}
        onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
      />
      {editing && <EditVisitor camp={camp} id={editing} onClose={() => setEditing(null)} />}
    </Section>
  );
}

/** Corrects a person's details, or adds the vital signs taken after they were recorded. */
function EditVisitor({ camp, id, onClose }: { camp: CampForVisitors; id: string; onClose: () => void }) {
  const visitor = useQuery(campVisitorQueries.detail(camp.id, id));
  // The form keeps the person as first read: a refetch behind it must not overwrite what is being typed.
  const [opened, setOpened] = useState<CampVisitorDetail | null>(null);
  if (visitor.data && opened === null) {
    setOpened(visitor.data);
  }
  if (opened) {
    return <EditDialog camp={camp} visitor={opened} onClose={onClose} />;
  }
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 880 }}>
        <DialogBody>
          <DialogTitle>Edit person</DialogTitle>
          <DialogContent>
            {visitor.error ? (
              <ErrorState error={visitor.error} onRetry={() => void visitor.refetch()} />
            ) : (
              <LoadingState />
            )}
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function EditDialog({
  camp,
  visitor,
  onClose,
}: {
  camp: CampForVisitors;
  visitor: CampVisitorDetail;
  onClose: () => void;
}) {
  const notify = useNotify();
  const changed = useVisitorsChanged();
  const [saved] = useState<VisitorValues>(() => toValues(visitor));
  const [values, setValues] = useState<VisitorValues>(saved);
  const [removing, setRemoving] = useState(false);
  const save = useMutation({
    mutationFn: () =>
      campVisitorApi.correct(
        camp.id,
        visitor.id,
        toRequest(values.person, values.vitals, { version: visitor.version }),
      ),
    onSuccess: (result) => {
      const critical = result.flags.filter((f) => f.severity === 'Critical').map((f) => f.message);
      if (critical.length > 0) {
        notify.warning(`No. ${result.serialNumber} saved`, `${critical.join('; ')}. Show the camp doctor now.`);
      } else {
        notify.success(`No. ${result.serialNumber} saved`);
      }
      changed();
      onClose();
    },
  });
  const remove = useMutation({
    mutationFn: (reason: string) => campVisitorApi.enteredInError(camp.id, visitor.id, reason, visitor.version),
    onSuccess: () => {
      notify.success(`No. ${visitor.serialNumber} taken off the camp`);
      changed();
      onClose();
    },
    onError: (error) => notify.error(error, 'Nothing was changed'),
  });
  const guard = useUnsavedChanges({ dirty: !sameValues(values, saved), busy: save.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 880, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>
            Edit No. {visitor.serialNumber}, {visitor.name}
          </DialogTitle>
          <DialogContent>
            <CampVisitorForm
              values={values}
              onChange={(next) => {
                setValues(next);
                if (save.error) save.reset();
              }}
              onSave={() => save.mutate()}
              busy={save.isPending}
              error={save.error}
              saveLabel="Save"
              extraActions={
                <>
                  {camp.status === 'Open' && (
                    <Button icon={<DeleteRegular />} onClick={() => setRemoving(true)} disabled={save.isPending}>
                      Entered in error
                    </Button>
                  )}
                  <Button onClick={guard.requestClose} disabled={save.isPending}>
                    Cancel
                  </Button>
                </>
              }
            />
          </DialogContent>
        </DialogBody>
        {guard.dialogs}
        <ReasonDialog
          open={removing}
          title={`Take No. ${visitor.serialNumber} off this camp?`}
          description="For a person entered twice or by mistake. They are no longer counted; the entry and your reason are kept."
          confirmLabel="Take off"
          destructive
          busy={remove.isPending}
          onConfirm={(reason) => remove.mutate(reason)}
          onCancel={() => setRemoving(false)}
        />
      </DialogSurface>
    </Dialog>
  );
}
