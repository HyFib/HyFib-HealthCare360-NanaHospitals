import {
  Button,
  Caption1,
  Field,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { EditRegular, SearchRegular } from '@fluentui/react-icons';
import { todayIso } from '@hc360/core';
import {
  EmptyState,
  ErrorState,
  leavesScreen,
  LoadingState,
  Page,
  PageHeader,
  sameValues,
  Section,
  useLeaveGuard,
  type Leaves,
  type Place,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useRef, useState } from 'react';
import { Can } from '@/lib/permissions';
import { CampVisitorForm } from '@/modules/camp-records/CampVisitorForm';
import {
  campChoice,
  campToShow,
  campVisitorApi,
  campVisitorQueries,
  emptyVisitor,
  toRequest,
  type CampForVisitors,
  type CampVisitorSaved,
  type VisitorValues,
} from '@/modules/camp-records/campVisitors';
import { CorrectVisitorDialog, type VisitorToCorrect } from '@/modules/camp-records/CorrectVisitorDialog';
import { CAMP_RECORDS_PERMISSIONS as P } from '@/modules/camp-records/permissions';
import { UploadVisitors } from '@/modules/camp-records/UploadVisitors';
import { emptyVitals } from '@/modules/emr/vitals';
import { campKeys, campStatusLabel } from '@/modules/pharmacy/camps';

interface CampVisitorSearch {
  camp?: string;
}

export const Route = createFileRoute('/_app/camp-records/enter')({
  validateSearch: (s: Record<string, unknown>): CampVisitorSearch => ({
    camp: typeof s.camp === 'string' && s.camp ? s.camp : undefined,
  }),
  component: CampVisitorsPage,
});

const useStyles = makeStyles({
  camp: { display: 'flex', flexWrap: 'wrap', gap: '8px 24px', alignItems: 'flex-end' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * The people seen at a medical camp, from an Excel file or one short form each. The administration's, unless the hospital
 * gives a role the entering alone: such a role has the form only, is told the number each was saved under, and cannot open
 * them again.
 */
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
        title="Record camp visitors"
        subtitle="Everyone seen at a medical camp. Once saved, only an administrator can open a person's details."
        actions={
          <Can permission={P.manage}>
            <Button icon={<SearchRegular />} onClick={() => void navigate({ to: '/camp-records', search: {} })}>
              Camp records
            </Button>
          </Can>
        }
      />
      {camps.isLoading && <LoadingState />}
      {camps.error && <ErrorState error={camps.error} onRetry={() => void camps.refetch()} />}
      {camps.data && choices.length === 0 && !search.camp && (
        <EmptyState
          title="No camp is open"
          description="The pharmacy adds a camp under Pharmacy, Medical camps. Its visitors are then entered here."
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
                    {campChoice(c)}
                  </option>
                ))}
              </Select>
            </Field>
            {camp.data && camp.data.peopleRecorded !== null && (
              <Text>
                <Text weight="semibold">{camp.data.peopleRecorded}</Text> recorded
                {!!camp.data.withoutVitals && `, ${camp.data.withoutVitals} without vital signs`}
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
      {camp.data?.status === 'Open' && (
        <Can permission={P.manage}>
          <Section title="From an Excel file">
            <UploadVisitors key={camp.data.id} camp={camp.data} />
          </Section>
        </Can>
      )}
      {camp.data && (
        // Keyed by the camp: a person half typed belongs to the camp they were typed at.
        <NewVisitor key={camp.data.id} camp={camp.data} />
      )}
    </Page>
  );
}

const campOf = (place: Place) => (place.search as CampVisitorSearch | undefined)?.camp;

const leavesCamp: Leaves = (current, next) => leavesScreen(current, next) || campOf(current) !== campOf(next);

/** Who was saved last: what was typed, less the Aadhaar number, of which only the last digits show. */
const toCorrect = (saved: CampVisitorSaved, typed: VisitorValues, onFile: string | null = null): VisitorToCorrect => {
  const last4 = typed.person.aadhaar.replace(/\D/g, '').slice(-4);
  return {
    id: saved.id,
    serialNumber: saved.serialNumber,
    version: saved.version,
    values: { ...typed, person: { ...typed.person, aadhaar: '', aadhaarConsent: false, removeAadhaar: false } },
    aadhaarLast4: typed.person.removeAadhaar ? null : last4 || onFile,
  };
};

/** The next person. The form empties once they are saved, and the name takes the focus again. */
function NewVisitor({ camp }: { camp: CampForVisitors }) {
  const queryClient = useQueryClient();
  const nameRef = useRef<HTMLInputElement>(null);
  const [values, setValues] = useState<VisitorValues>(emptyVisitor);
  const [last, setLast] = useState<{ person: VisitorToCorrect; critical: string[] } | null>(null);
  const [correcting, setCorrecting] = useState(false);
  const show = (person: VisitorToCorrect, saved: CampVisitorSaved) =>
    setLast({ person, critical: saved.flags.filter((f) => f.severity === 'Critical').map((f) => f.message) });
  const save = useMutation({
    mutationFn: (confirmed: boolean) =>
      campVisitorApi.record(camp.id, toRequest(values.person, values.vitals, { confirmedNotRepeated: confirmed })),
    onSuccess: (saved) => {
      show(toCorrect(saved, values), saved);
      // The thermometer's unit and when the glucose is taken stay as they are for the whole camp.
      setValues({
        person: emptyVisitor.person,
        vitals: {
          ...emptyVitals,
          temperatureUnit: values.vitals.temperatureUnit,
          glucoseTiming: values.vitals.glucoseTiming,
        },
      });
      void queryClient.invalidateQueries({ queryKey: campKeys.all });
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
          This camp is {campStatusLabel[camp.status].toLowerCase()}, so nobody is added to it. An administrator can
          still correct a person&apos;s details.
        </MessageBarBody>
      </MessageBar>
    );
  }

  return (
    <Section title="One person at a time">
      {last && (
        <MessageBar
          intent={last.critical.length > 0 ? 'error' : 'success'}
          layout="multiline"
          style={{ marginBottom: 12 }}
        >
          <MessageBarBody>
            <MessageBarTitle>
              Saved No. {last.person.serialNumber}, {last.person.values.person.name.trim()}.
            </MessageBarTitle>
            {last.critical.length > 0 && ` ${last.critical.join('; ')}. Show the camp doctor now.`}
          </MessageBarBody>
          <MessageBarActions>
            <Button size="small" icon={<EditRegular />} onClick={() => setCorrecting(true)} disabled={save.isPending}>
              Correct this entry
            </Button>
          </MessageBarActions>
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
      {last && correcting && (
        <CorrectVisitorDialog
          visitor={last.person}
          onSaved={(saved, typed) => show(toCorrect(saved, typed, last.person.aadhaarLast4), saved)}
          onClose={() => setCorrecting(false)}
        />
      )}
    </Section>
  );
}
