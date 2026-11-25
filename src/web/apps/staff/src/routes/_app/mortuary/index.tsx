import {
  Badge,
  Button,
  Caption1,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Spinner,
  Switch,
  Tab,
  TabList,
  Text,
  Textarea,
} from '@fluentui/react-components';
import { AddRegular, ArrowExitRegular, PrintRegular } from '@fluentui/react-icons';
import { formatDateTime, todayIso } from '@hc360/core';
import { DataTable, FilterBar, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useServerDocuments } from '@/lib/documents';
import { usePermission } from '@/lib/permissions';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { fromIstInput } from '@/modules/inpatient/time';
import { errorMessage } from '@/modules/lab/common/errors';
import {
  BILL_STATUS_LABELS,
  clearanceFromForm,
  EMPTY_CLEARANCE,
  EMPTY_TAG,
  isMedicoLegal,
  MORTUARY_PERMISSIONS,
  MORTUARY_READERS,
  mortuaryApi,
  needsPoliceClearance,
  mortuaryKeys,
  mortuaryQueries,
  parseSlotCodes,
  RELEASE_LABELS,
  releaseProblems,
  SOURCE_LABELS,
  tagFromForm,
  type Body,
  type BodySource,
  type BodyStatus,
  type ClearanceForm,
  type MortuarySlot,
  type ReleaseCheck,
  type ReleaseTo,
  type TagForm,
} from '@/modules/mortuary/api';
import { PatientPicker, type PickedPatient } from '@/modules/patients/PatientPicker';
import type { WitnessConfirmed } from '@/modules/witness/api';
import { WitnessPanel } from '@/modules/witness/WitnessPanel';

type MortuaryTab = 'slots' | 'register' | 'setup';
const TABS: MortuaryTab[] = ['slots', 'register', 'setup'];

export const Route = createFileRoute('/_app/mortuary/')({
  validateSearch: (s: Record<string, unknown>): { tab?: MortuaryTab } => ({
    tab: TABS.includes(s.tab as MortuaryTab) ? (s.tab as MortuaryTab) : undefined,
  }),
  component: () => (
    <RequirePermission permission={MORTUARY_READERS} what="the mortuary">
      <MortuaryPage />
    </RequirePermission>
  ),
});

const daysAgo = (days: number) => {
  const d = new Date(`${todayIso()}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() - days);
  return d.toISOString().slice(0, 10);
};

const blankToNull = (s: string) => (s.trim() ? s.trim() : null);

/**
 * The mortuary: who is in which cold-storage slot, bodies received and released with the authority each needs, and the
 * register. A body kept beyond 72 hours unreleased is unclaimed: the police are to be told.
 */
function MortuaryPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canManage = usePermission(MORTUARY_PERMISSIONS.manage);
  const canConfigure = usePermission(MORTUARY_PERMISSIONS.configure);
  const tabs = TABS.filter((t) => (t === 'setup' ? canConfigure : t === 'register' ? canManage : true));
  const tab = search.tab && tabs.includes(search.tab) ? search.tab : 'slots';

  return (
    <Page>
      <PageHeader
        title="Mortuary"
        subtitle="Receive a body into a cold-storage slot, and release it to the relatives, the police, a medical college or the municipality on the authority its case needs."
      />
      <TabList selectedValue={tab} onTabSelect={(_, d) => void navigate({ search: { tab: d.value as MortuaryTab } })}>
        <Tab value="slots">Cold storage</Tab>
        {canManage && <Tab value="register">Register</Tab>}
        {canConfigure && <Tab value="setup">Set up slots</Tab>}
      </TabList>
      {tab === 'slots' && <SlotsTab />}
      {tab === 'register' && <RegisterTab />}
      {tab === 'setup' && <SetupTab />}
    </Page>
  );
}

function SlotsTab() {
  const canManage = usePermission(MORTUARY_PERMISSIONS.manage);
  const slots = useQuery(mortuaryQueries.slots());
  const [receiving, setReceiving] = useState(false);
  const [releasing, setReleasing] = useState<string | null>(null);
  const active = (slots.data ?? []).filter((s) => s.isActive || s.bodyId);
  const free = active.filter((s) => s.isActive && !s.bodyId);
  const unclaimed = active.filter((s) => s.unclaimed).length;

  return (
    <Section
      flush
      actions={
        canManage && (
          <Button appearance="primary" icon={<AddRegular />} onClick={() => setReceiving(true)} disabled={!free.length}>
            Receive a body
          </Button>
        )
      }
    >
      <div style={{ padding: '8px 16px 12px', display: 'flex', flexDirection: 'column', gap: 8 }}>
        {slots.data && (
          <Caption1>
            {active.length - free.length} of {active.length} slots occupied
          </Caption1>
        )}
        {unclaimed > 0 && (
          <MessageBar intent="warning">
            <MessageBarBody>
              <MessageBarTitle>Unclaimed</MessageBarTitle>
              {unclaimed === 1 ? 'One body has' : `${unclaimed} bodies have`} been kept beyond 72 hours unclaimed. Tell
              the police station so they can trace the family or clear disposal.
            </MessageBarBody>
          </MessageBar>
        )}
      </div>
      <DataTable<MortuarySlot>
        ariaLabel="Cold-storage slots"
        rows={slots.data ? active : undefined}
        loading={slots.isLoading}
        error={slots.error}
        onRetry={() => void slots.refetch()}
        getRowId={(s) => s.id}
        size="small"
        columns={[
          { key: 'code', header: 'Slot', width: 100, render: (s) => <Text weight="semibold">{s.code}</Text> },
          { key: 'chamber', header: 'Chamber', width: 140, render: (s) => s.chamber ?? '—' },
          {
            key: 'body',
            header: 'Body',
            render: (s) =>
              s.bodyId ? (
                <span>
                  {s.name}
                  <Caption1 block>{s.bodyNumber}</Caption1>
                </span>
              ) : (
                <Badge appearance="tint" color="success">
                  Free
                </Badge>
              ),
          },
          {
            key: 'received',
            header: 'Received',
            width: 200,
            render: (s) =>
              s.receivedAt && (
                <span>
                  {formatDateTime(s.receivedAt)}
                  {s.unclaimed && (
                    <Badge size="small" appearance="filled" color="danger" style={{ marginLeft: 6 }}>
                      Unclaimed
                    </Badge>
                  )}
                </span>
              ),
          },
        ]}
        rowActions={(s) =>
          canManage &&
          s.bodyId && (
            <Button size="small" icon={<ArrowExitRegular />} onClick={() => setReleasing(s.bodyId)}>
              Release
            </Button>
          )
        }
        emptyTitle="No slots set up"
        emptyDescription="The administrator sets up the cold-storage slots under Set up slots."
      />
      {receiving && <ReceiveDialog slots={free} onClose={() => setReceiving(false)} />}
      {releasing && <ReleaseDialog bodyId={releasing} onClose={() => setReleasing(null)} />}
    </Section>
  );
}

function ReceiveDialog({ slots, onClose }: { slots: MortuarySlot[]; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [source, setSource] = useState<BodySource>('InHospitalDeath');
  const [patient, setPatient] = useState<PickedPatient | null>(null);
  const [name, setName] = useState('');
  const [identified, setIdentified] = useState(true);
  const [sex, setSex] = useState('');
  const [age, setAge] = useState('');
  const [diedAt, setDiedAt] = useState('');
  const [broughtBy, setBroughtBy] = useState('');
  const [isMlc, setIsMlc] = useState(false);
  const [mlcNumber, setMlcNumber] = useState('');
  const [policeStation, setPoliceStation] = useState('');
  const [marks, setMarks] = useState('');
  const [belongings, setBelongings] = useState('');
  const [slotId, setSlotId] = useState(slots[0]?.id ?? '');
  const [tried, setTried] = useState(false);
  const linked = source === 'InHospitalDeath';
  const needsPolice = isMlc || source === 'Police';
  const problems = {
    patient: linked && !patient ? 'Choose the patient who died in the hospital.' : null,
    name: !linked && !name.trim() ? 'Give the name, or describe an unidentified body.' : null,
    police: needsPolice && !policeStation.trim() ? 'Name the police station.' : null,
    slot: slotId ? null : 'Choose a free slot.',
  };
  const valid = Object.values(problems).every((p) => p === null);
  const show = (p: string | null) => (tried ? (p ?? undefined) : undefined);
  const save = useMutation({
    mutationFn: () =>
      mortuaryApi.receive({
        source,
        patientId: linked ? (patient?.id ?? null) : null,
        name: linked ? null : name.trim(),
        identified: linked || identified,
        sex: linked ? null : blankToNull(sex),
        ageYears: linked || !age.trim() ? null : Number(age),
        diedAt: linked ? null : fromIstInput(diedAt),
        broughtBy: blankToNull(broughtBy),
        isMlc: isMlc || source === 'Police',
        mlcNumber: blankToNull(mlcNumber),
        policeStation: blankToNull(policeStation),
        identificationMarks: blankToNull(marks),
        belongings: blankToNull(belongings),
        slotId,
      }),
    onSuccess: (body) => {
      void queryClient.invalidateQueries({ queryKey: mortuaryKeys.all });
      notify.success('Body received', `${body.number} in slot ${body.slotCode}.`);
      onClose();
    },
  });

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !save.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 620 }}>
        <form
          onSubmit={(event) => {
            event.preventDefault();
            setTried(true);
            if (valid && !save.isPending) {
              save.mutate();
            }
          }}
        >
          <DialogBody>
            <DialogTitle>Receive a body</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              {save.error && (
                <MessageBar intent="error">
                  <MessageBarBody>{errorMessage(save.error, 'The body could not be received.')}</MessageBarBody>
                </MessageBar>
              )}
              <Field label="Received from" required>
                <Select value={source} onChange={(_, d) => setSource(d.value as BodySource)}>
                  {(Object.keys(SOURCE_LABELS) as BodySource[]).map((s) => (
                    <option key={s} value={s}>
                      {SOURCE_LABELS[s]}
                    </option>
                  ))}
                </Select>
              </Field>
              {linked ? (
                <PatientPicker
                  value={patient}
                  onChange={setPatient}
                  required
                  validationMessage={show(problems.patient)}
                  hint="The death must be certified, or the stay discharged as expired, first. A medico-legal visit makes the body medico-legal."
                />
              ) : (
                <>
                  <Field
                    label="Name"
                    required
                    validationMessage={show(problems.name)}
                    hint='For an unidentified body, a description such as "Unknown male, about 40".'
                  >
                    <Input value={name} maxLength={200} onChange={(_, d) => setName(d.value)} />
                  </Field>
                  <Checkbox checked={identified} onChange={(_, d) => setIdentified(!!d.checked)} label="Identified" />
                  <div style={{ display: 'flex', gap: 12 }}>
                    <Field label="Sex" style={{ flex: 1 }}>
                      <Select value={sex} onChange={(_, d) => setSex(d.value)}>
                        <option value="">Not known</option>
                        <option value="Male">Male</option>
                        <option value="Female">Female</option>
                        <option value="Other">Other</option>
                      </Select>
                    </Field>
                    <Field label="Age (years)" style={{ flex: 1 }}>
                      <Input type="number" min={0} max={130} value={age} onChange={(_, d) => setAge(d.value)} />
                    </Field>
                    <Field label="Died (if known)" style={{ flex: 2 }}>
                      <Input type="datetime-local" value={diedAt} onChange={(_, d) => setDiedAt(d.value)} />
                    </Field>
                  </div>
                </>
              )}
              <Field label="Brought by">
                <Input value={broughtBy} maxLength={200} onChange={(_, d) => setBroughtBy(d.value)} />
              </Field>
              {source !== 'Police' && (
                <Switch checked={isMlc} onChange={(_, d) => setIsMlc(d.checked)} label="Medico-legal case" />
              )}
              {needsPolice && (
                <div style={{ display: 'flex', gap: 12 }}>
                  <Field label="MLC / FIR number" style={{ flex: 1 }}>
                    <Input value={mlcNumber} maxLength={64} onChange={(_, d) => setMlcNumber(d.value)} />
                  </Field>
                  <Field label="Police station" required validationMessage={show(problems.police)} style={{ flex: 2 }}>
                    <Input value={policeStation} maxLength={200} onChange={(_, d) => setPoliceStation(d.value)} />
                  </Field>
                </div>
              )}
              <Field label="Identification marks">
                <Textarea value={marks} maxLength={1000} onChange={(_, d) => setMarks(d.value)} />
              </Field>
              <Field label="Belongings received with the body" hint="Jewellery, money, clothes, phone…">
                <Textarea value={belongings} maxLength={2000} onChange={(_, d) => setBelongings(d.value)} />
              </Field>
              <Field label="Slot" required validationMessage={show(problems.slot)}>
                <Select value={slotId} onChange={(_, d) => setSlotId(d.value)}>
                  {slots.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.code}
                      {s.chamber ? ` · ${s.chamber}` : ''}
                    </option>
                  ))}
                </Select>
              </Field>
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={save.isPending}>
                Cancel
              </Button>
              <Button
                type="submit"
                appearance="primary"
                disabled={save.isPending}
                icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                Receive
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

function ReleaseDialog({ bodyId, onClose }: { bodyId: string; onClose: () => void }) {
  const body = useQuery({ queryKey: ['mortuary', 'body', bodyId], queryFn: () => mortuaryApi.get(bodyId) });
  return body.data ? (
    <ReleaseForm body={body.data} onClose={onClose} />
  ) : (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 400 }}>
        <DialogBody>
          <DialogTitle>Release</DialogTitle>
          <DialogContent>
            {body.error ? (
              <MessageBar intent="error">
                <MessageBarBody>{errorMessage(body.error, 'The body could not be opened.')}</MessageBarBody>
              </MessageBar>
            ) : (
              <Spinner label="Opening…" />
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>Close</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/**
 * The MCCD and the bill, as the release finds them. The bill is shown and never a reason to hold the body: dues with no
 * approval of management are flagged to billing when the body goes.
 */
function ReleaseStanding({
  check,
  to,
  mccdProblem,
}: {
  check: ReleaseCheck | undefined;
  to: ReleaseTo | '';
  mccdProblem: string | undefined;
}) {
  if (!check) {
    return null;
  }
  const asked = to !== '' && check.mccdRequiredFor.includes(to);
  return (
    <>
      {check.mccd && (
        <MessageBar intent={check.mccd.settled ? 'success' : asked ? 'error' : 'warning'}>
          <MessageBarBody>
            <MessageBarTitle>MCCD</MessageBarTitle>
            {check.mccd.words}
          </MessageBarBody>
        </MessageBar>
      )}
      {!check.mccd && check.mccdRequiredFor.length > 0 && (
        <MessageBar intent={asked ? 'error' : 'warning'}>
          <MessageBarBody>
            <MessageBarTitle>MCCD</MessageBarTitle>
            Not issued yet: relatives take the body, and it is donated, only once the doctor has issued it.
          </MessageBarBody>
        </MessageBar>
      )}
      {mccdProblem && !check.mccd?.settled && (
        <MessageBar intent="error">
          <MessageBarBody>{mccdProblem}</MessageBarBody>
        </MessageBar>
      )}
      {check.billStatus && (
        <MessageBar intent={check.billStatus === 'DuesOutstanding' ? 'warning' : 'info'}>
          <MessageBarBody>
            <MessageBarTitle>Bill: {BILL_STATUS_LABELS[check.billStatus]}</MessageBarTitle>
            {check.billStatus === 'Settled'
              ? 'Nothing is due.'
              : `Rs. ${(check.duesAmount ?? 0).toLocaleString('en-IN')} is due. The body is not held for dues${
                  check.billStatus === 'DuesOutstanding'
                    ? ': billing is told, as management has not approved leaving with them.'
                    : '.'
                }`}
          </MessageBarBody>
        </MessageBar>
      )}
    </>
  );
}

function ReleaseForm({ body, onClose }: { body: Body; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const { print } = useServerDocuments();
  const [to, setTo] = useState<ReleaseTo | ''>('');
  const [receivedBy, setReceivedBy] = useState('');
  const [relationship, setRelationship] = useState('');
  const [idProof, setIdProof] = useState('');
  const [clearance, setClearance] = useState<ClearanceForm>(EMPTY_CLEARANCE);
  const [tag, setTag] = useState<TagForm>(EMPTY_TAG);
  const [handedOver, setHandedOver] = useState(true);
  const [notes, setNotes] = useState('');
  const [witness, setWitness] = useState<WitnessConfirmed | null>(null);
  const [tried, setTried] = useState(false);
  const check = useQuery({ ...mortuaryQueries.releaseCheck(body.id), staleTime: 0 });
  const witnessed = needsPoliceClearance(body, to, check.data?.medicoLegal === true);
  const problems = releaseProblems(body, {
    to,
    receivedBy,
    relationship,
    idProof,
    clearance,
    tag,
    check: check.data,
    witnessed: witness !== null,
  });
  const valid = Object.values(problems).every((p) => p === null);
  const show = (p: string | null) => (tried ? (p ?? undefined) : undefined);
  const save = useMutation({
    mutationFn: () =>
      mortuaryApi.release(body.id, {
        to: to as ReleaseTo,
        receivedBy: receivedBy.trim(),
        relationship: blankToNull(relationship),
        idProof: blankToNull(idProof),
        clearance: witnessed ? clearanceFromForm(clearance) : null,
        belongingsHandedOver: handedOver,
        notes: blankToNull(notes),
        version: body.version,
        witnessConfirmationId: witnessed ? (witness?.confirmationId ?? null) : null,
        tag: tagFromForm(body, tag),
      }),
    onSuccess: (released) => {
      void queryClient.invalidateQueries({ queryKey: mortuaryKeys.all });
      notify.success('Body released', released.number);
      print.mutate(mortuaryApi.slip(released.id));
      onClose();
    },
    // A witness's confirmation is spent once: after a refusal the witness confirms again.
    onError: () => setWitness(null),
  });

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !save.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <form
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            setTried(true);
            if (valid && !save.isPending) {
              save.mutate();
            }
          }}
        >
          <DialogBody>
            <DialogTitle>
              Release {body.name} ({body.number})
            </DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              {save.error && (
                <MessageBar intent="error">
                  <MessageBarBody>{errorMessage(save.error, 'The body could not be released.')}</MessageBarBody>
                </MessageBar>
              )}
              {body.isMlc && (
                <MessageBar intent="warning">
                  <MessageBarBody>
                    <MessageBarTitle>Medico-legal</MessageBarTitle>
                    {body.mlcNumber ?? 'no number'}, {body.policeStation}: to the family only on the police&apos;s
                    clearance, witnessed by a second member of staff; never for donation.
                  </MessageBarBody>
                </MessageBar>
              )}
              {!body.isMlc && isMedicoLegal(body, check.data?.medicoLegal === true) && (
                <MessageBar intent="warning">
                  <MessageBarBody>
                    <MessageBarTitle>Medico-legal</MessageBarTitle>
                    {body.source === 'InHospitalDeath'
                      ? "The hospital's own death certificate (MCCD) calls this death medico-legal"
                      : 'A body brought dead, or by the police, is the police’s case'}
                    : to the family only on the police&apos;s clearance, witnessed by a second member of staff, never on
                    the MCCD; never for donation.
                  </MessageBarBody>
                </MessageBar>
              )}
              <ReleaseStanding check={check.data} to={to} mccdProblem={show(problems.mccd)} />
              <Field label="Released to" required validationMessage={show(problems.to)}>
                <Select value={to} onChange={(_, d) => setTo(d.value as ReleaseTo | '')}>
                  <option value="">Choose…</option>
                  {(Object.keys(RELEASE_LABELS) as ReleaseTo[]).map((r) => (
                    <option key={r} value={r}>
                      {RELEASE_LABELS[r]}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label="Received by" required validationMessage={show(problems.receivedBy)}>
                <Input value={receivedBy} maxLength={200} onChange={(_, d) => setReceivedBy(d.value)} />
              </Field>
              {to === 'Relatives' && (
                <Field label="Relationship" required validationMessage={show(problems.relationship)}>
                  <Input value={relationship} maxLength={64} onChange={(_, d) => setRelationship(d.value)} />
                </Field>
              )}
              {(to === 'Relatives' || to === 'PoliceForPostMortem') && (
                <Field
                  label={to === 'Relatives' ? 'Identity proof' : "Officer's name, number and station"}
                  required
                  validationMessage={show(problems.idProof)}
                >
                  <Input value={idProof} maxLength={200} onChange={(_, d) => setIdProof(d.value)} />
                </Field>
              )}
              {witnessed && (
                <fieldset
                  style={{ border: 'none', padding: 0, margin: 0, display: 'flex', flexDirection: 'column', gap: 8 }}
                >
                  <legend>
                    <Text weight="semibold">Police clearance</Text>
                  </legend>
                  <Field label="Police station" required validationMessage={show(problems.clearanceStation)}>
                    <Input
                      value={clearance.station}
                      maxLength={200}
                      onChange={(_, d) => setClearance({ ...clearance, station: d.value })}
                    />
                  </Field>
                  <Field
                    label="Inquest or FIR number"
                    required
                    validationMessage={show(problems.clearanceCaseNumber)}
                    hint="As the police wrote it, for example 211/2026."
                  >
                    <Input
                      value={clearance.caseNumber}
                      maxLength={100}
                      onChange={(_, d) => setClearance({ ...clearance, caseNumber: d.value })}
                    />
                  </Field>
                  <Field label="Officer's name" required validationMessage={show(problems.clearanceOfficerName)}>
                    <Input
                      value={clearance.officerName}
                      maxLength={120}
                      onChange={(_, d) => setClearance({ ...clearance, officerName: d.value })}
                    />
                  </Field>
                  <Field label="Officer's number" required validationMessage={show(problems.clearanceOfficerNumber)}>
                    <Input
                      value={clearance.officerNumber}
                      maxLength={40}
                      onChange={(_, d) => setClearance({ ...clearance, officerNumber: d.value })}
                    />
                  </Field>
                  <Field label="Date of the clearance" required validationMessage={show(problems.clearanceDate)}>
                    <Input
                      type="date"
                      value={clearance.date}
                      max={todayIso()}
                      onChange={(_, d) => setClearance({ ...clearance, date: d.value })}
                    />
                  </Field>
                </fieldset>
              )}
              <fieldset
                style={{ border: 'none', padding: 0, margin: 0, display: 'flex', flexDirection: 'column', gap: 8 }}
              >
                <legend>
                  <Text weight="semibold">Read the body&apos;s tag</Text>
                </legend>
                <Caption1>
                  The wrong body is never handed over: both identifiers on the tag must match this record.
                </Caption1>
                <Field label="Tag number" required validationMessage={show(problems.tagNumber)}>
                  <Input
                    value={tag.tagNumber}
                    maxLength={24}
                    onChange={(_, d) => setTag({ ...tag, tagNumber: d.value })}
                  />
                </Field>
                {body.patientId ? (
                  <Field label="UHID on the tag" required validationMessage={show(problems.tagUhid)}>
                    <Input value={tag.uhid} maxLength={40} onChange={(_, d) => setTag({ ...tag, uhid: d.value })} />
                  </Field>
                ) : (
                  <>
                    <Field label="Name or description on the tag" required validationMessage={show(problems.tagName)}>
                      <Input value={tag.name} maxLength={200} onChange={(_, d) => setTag({ ...tag, name: d.value })} />
                    </Field>
                    {body.ageYears !== null && (
                      <Field label="Age on the tag" required validationMessage={show(problems.tagAge)}>
                        <Input
                          inputMode="numeric"
                          value={tag.ageYears}
                          maxLength={3}
                          onChange={(_, d) => setTag({ ...tag, ageYears: d.value })}
                        />
                      </Field>
                    )}
                  </>
                )}
              </fieldset>
              {witnessed && (
                <>
                  <WitnessPanel
                    purpose="mortuary.release"
                    patientId={body.patientId}
                    witness={witness}
                    onChange={setWitness}
                    legend="Witness to the release (a second member of the mortuary staff, at this screen)"
                    description="A body released on the police's clearance is witnessed: the second member of staff types their own user name and password here. Nothing is signed in, and the password is not kept."
                  />
                  {show(problems.witness) && (
                    <MessageBar intent="error">
                      <MessageBarBody>{problems.witness}</MessageBarBody>
                    </MessageBar>
                  )}
                </>
              )}
              {body.belongings && (
                <Checkbox
                  checked={handedOver}
                  onChange={(_, d) => setHandedOver(!!d.checked)}
                  label={`Belongings handed over: ${body.belongings}`}
                />
              )}
              <Field label="Notes">
                <Textarea value={notes} maxLength={1000} onChange={(_, d) => setNotes(d.value)} />
              </Field>
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={save.isPending}>
                Cancel
              </Button>
              <Button
                type="submit"
                appearance="primary"
                disabled={save.isPending}
                icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                Release and print the slip
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

function RegisterTab() {
  const [status, setStatus] = useState<BodyStatus | ''>('');
  const [from, setFrom] = useState(daysAgo(30));
  const [to, setTo] = useState(todayIso());
  const register = useQuery(mortuaryQueries.register(status || null, from, to));
  const { print } = useServerDocuments();

  return (
    <Section flush>
      <FilterBar>
        <Field label="Status">
          <Select value={status} onChange={(_, d) => setStatus(d.value as BodyStatus | '')}>
            <option value="">All received</option>
            <option value="InStorage">In storage</option>
            <option value="Released">Released</option>
          </Select>
        </Field>
        <Field label="From">
          <Input type="date" value={from} onChange={(_, d) => setFrom(d.value)} disabled={status === 'InStorage'} />
        </Field>
        <Field label="To">
          <Input type="date" value={to} onChange={(_, d) => setTo(d.value)} disabled={status === 'InStorage'} />
        </Field>
      </FilterBar>
      <DataTable<Body>
        ariaLabel="Mortuary register"
        rows={register.data}
        loading={register.isLoading}
        error={register.error}
        onRetry={() => void register.refetch()}
        getRowId={(b) => b.id}
        size="small"
        columns={[
          {
            key: 'number',
            header: 'Register no.',
            width: 140,
            render: (b) => <Text font="monospace">{b.number}</Text>,
          },
          {
            key: 'name',
            header: 'Name',
            render: (b) => (
              <span>
                {b.name}
                {!b.identified && (
                  <Badge size="small" appearance="tint" color="warning" style={{ marginLeft: 6 }}>
                    Unidentified
                  </Badge>
                )}
                {b.isMlc && (
                  <Badge size="small" appearance="tint" color="danger" style={{ marginLeft: 6 }}>
                    MLC
                  </Badge>
                )}
                <Caption1 block>{[b.uhid, SOURCE_LABELS[b.source]].filter(Boolean).join(' · ')}</Caption1>
              </span>
            ),
          },
          {
            key: 'received',
            header: 'Received',
            width: 190,
            render: (b) => (
              <span>
                {formatDateTime(b.receivedAt)}
                <Caption1 block>Slot {b.slotCode}</Caption1>
              </span>
            ),
          },
          {
            key: 'released',
            header: 'Released',
            width: 220,
            render: (b) =>
              b.releasedAt ? (
                <span>
                  {formatDateTime(b.releasedAt)}
                  <Caption1 block>
                    {b.releasedTo && RELEASE_LABELS[b.releasedTo]}: {b.receivedBy}
                  </Caption1>
                  {b.policeClearance && <Caption1 block>{b.policeClearance}</Caption1>}
                  {b.mccdNumber && <Caption1 block>MCCD {b.mccdNumber}</Caption1>}
                  {b.billStatus === 'DuesOutstanding' && (
                    <Caption1 block>
                      Dues Rs. {(b.duesAmount ?? 0).toLocaleString('en-IN')} outstanding, flagged to billing
                    </Caption1>
                  )}
                </span>
              ) : (
                <Badge appearance="tint" color={b.unclaimed ? 'danger' : 'informative'}>
                  {b.unclaimed ? 'Unclaimed' : 'In storage'}
                </Badge>
              ),
          },
        ]}
        rowActions={(b) =>
          b.status === 'Released' && (
            <Button size="small" icon={<PrintRegular />} onClick={() => print.mutate(mortuaryApi.slip(b.id))}>
              Slip
            </Button>
          )
        }
        emptyTitle="No bodies in this period"
      />
    </Section>
  );
}

function SetupTab() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const slots = useQuery(mortuaryQueries.slots());
  const [codes, setCodes] = useState('');
  const [chamber, setChamber] = useState('');
  const save = useMutation({
    mutationFn: (input: Parameters<typeof mortuaryApi.saveSlots>[0]) => mortuaryApi.saveSlots(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: mortuaryKeys.all });
      notify.success('Slots saved');
      setCodes('');
    },
  });
  const newCodes = parseSlotCodes(codes);

  return (
    <Section flush>
      <div style={{ padding: '8px 16px 12px', display: 'flex', gap: 12, alignItems: 'end', flexWrap: 'wrap' }}>
        <Field label="New slots" hint="Labels on the chamber doors, one per line or separated by commas.">
          <Textarea value={codes} onChange={(_, d) => setCodes(d.value)} placeholder={'A-1, A-2, A-3'} />
        </Field>
        <Field label="Chamber">
          <Input value={chamber} maxLength={100} onChange={(_, d) => setChamber(d.value)} />
        </Field>
        <Button
          appearance="primary"
          icon={<AddRegular />}
          disabled={!newCodes.length || save.isPending}
          onClick={() =>
            save.mutate(
              newCodes.map((code) => ({
                id: null,
                code,
                chamber: blankToNull(chamber),
                isActive: true,
                version: null,
              })),
            )
          }
        >
          Add slots
        </Button>
      </div>
      {save.error && (
        <MessageBar intent="error">
          <MessageBarBody>{errorMessage(save.error, 'The slots could not be saved.')}</MessageBarBody>
        </MessageBar>
      )}
      <DataTable<MortuarySlot>
        ariaLabel="Slots"
        rows={slots.data}
        loading={slots.isLoading}
        error={slots.error}
        onRetry={() => void slots.refetch()}
        getRowId={(s) => s.id}
        size="small"
        columns={[
          { key: 'code', header: 'Slot', width: 120, render: (s) => s.code },
          { key: 'chamber', header: 'Chamber', render: (s) => s.chamber ?? '—' },
          { key: 'body', header: 'Holds', width: 160, render: (s) => s.bodyNumber ?? '—' },
          {
            key: 'active',
            header: 'In use',
            width: 120,
            render: (s) => (
              <Switch
                aria-label={`Slot ${s.code} in use`}
                checked={s.isActive}
                disabled={save.isPending || (!!s.bodyId && s.isActive)}
                onChange={(_, d) =>
                  save.mutate([{ id: s.id, code: s.code, chamber: s.chamber, isActive: d.checked, version: s.version }])
                }
              />
            ),
          },
        ]}
        emptyTitle="No slots yet"
        emptyDescription="Add the slots of each cold chamber above."
      />
    </Section>
  );
}
