import {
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
  SearchBox,
  Select,
  Switch,
  Text,
} from '@fluentui/react-components';
import {
  AddRegular,
  DoorArrowRightRegular,
  InfoRegular,
  PrintRegular,
  ProhibitedRegular,
  WrenchRegular,
} from '@fluentui/react-icons';
import {
  escapeHtml,
  formatDateTime,
  letterheadHtml,
  normalizePhone,
  printDocument,
  printHtml,
  templateFor,
  todayIso,
  useDebouncedValue,
  type Letterhead,
} from '@hc360/core';
import {
  barcodeSvg,
  ConfirmDialog,
  DataTable,
  FilterBar,
  FormGrid,
  Page,
  PageHeader,
  Section,
  StatusBadge,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
  WholeText,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { api } from '@/lib/api';
import { useLetterhead } from '@/lib/letterhead';
import {
  frontOfficeQueries,
  type IssueVisitorPassRequest,
  type VisitorKind,
  type VisitorPassDto,
} from '@/modules/front-office/api';
import {
  HospitalVisitDetailsDialog,
  RecordHospitalVisitDialog,
  RepairDoneDialog,
} from '@/modules/front-office/HospitalVisitDialogs';
import { canRecordRepair, passKindLabel, VISITOR_KINDS } from '@/modules/front-office/hospitalVisits';
import { AADHAAR_CONSENT_LABEL, AADHAAR_INVALID, maskedAadhaar, openPath } from '@/modules/patients/aadhaar';
import { OpenAadhaarButton } from '@/modules/patients/PatientAadhaar';
import { PatientPicker, type PickedPatient } from '@/modules/patients/PatientPicker';
import { isValidAadhaar } from '@/modules/patients/validation';

export const Route = createFileRoute('/_app/front-office/visitors')({
  component: VisitorPassesPage,
});

const ID_PROOFS = ['Aadhaar', 'Driving licence', 'Voter ID', 'PAN card', 'Passport', 'Employee ID', 'Other'];

const PASS_TITLES: Record<VisitorKind, string> = {
  Patient: 'VISITOR PASS',
  Management: 'MANAGEMENT VISITOR',
  Repair: 'REPAIR WORK',
};

async function printPass(pass: VisitorPassDto, letterhead: Letterhead) {
  const barcode = await barcodeSvg(pass.passNumber, 'code128', { height: 8 });
  const template = templateFor(letterhead, 'other');
  const line = (label: string, value: string | null) => (value ? `<div>${label}: ${escapeHtml(value)}</div>` : '');
  const body = `
    <div class="pass">
      ${letterheadHtml(letterhead, template, { compact: true })}
      <div class="title">${pass.isAttendant ? 'ATTENDANT PASS' : PASS_TITLES[pass.kind]}</div>
      <div class="name">${escapeHtml(pass.visitorName)}</div>
      ${line('Visiting', pass.patientName)}
      ${line('From', pass.organisation)}
      ${pass.kind === 'Management' ? line('To meet', pass.personToMeet) : ''}
      ${pass.kind === 'Repair' ? line('Work', pass.purpose) : ''}
      ${line(pass.kind === 'Patient' ? 'Ward / bed' : 'Place', pass.location)}
      <div class="barcode">${barcode}</div>
      <div class="number">${escapeHtml(pass.passNumber)}</div>
      <div class="valid">Valid until ${escapeHtml(formatDateTime(pass.validUntil))}</div>
    </div>`;
  const styles = `
    .pass { width: 72mm; font-family: 'Segoe UI', sans-serif; text-align: center; font-size: 10pt; }
    .title { margin: 4px 0; letter-spacing: 2px; font-weight: 700; }
    .name { font-size: 14pt; font-weight: 700; }
    .barcode svg { width: 100%; height: 12mm; margin-top: 6px; }
    .number { font-family: Consolas, monospace; }
    .valid { margin-top: 4px; font-weight: 600; }`;
  await printHtml(printDocument(body, { title: `Pass ${pass.passNumber}`, pageSize: 'Receipt80', styles, template }), {
    pageSize: 'Receipt80',
    silent: true,
  });
}

function VisitorPassesPage() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const letterhead = useLetterhead();
  const [activeOnly, setActiveOnly] = useState(true);
  const [kind, setKind] = useState<VisitorKind | ''>('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [page, setPage] = useState(1);
  const [term, setTerm] = useState('');
  const search = useDebouncedValue(term.trim(), 300);
  const [issuing, setIssuing] = useState(false);
  const [recording, setRecording] = useState(false);
  const [revoking, setRevoking] = useState<VisitorPassDto | null>(null);
  const [repairing, setRepairing] = useState<VisitorPassDto | null>(null);
  const [details, setDetails] = useState<VisitorPassDto | null>(null);
  const passes = useQuery(
    frontOfficeQueries.visitorPasses({
      activeOnly,
      kind: kind || undefined,
      // The days are for looking back, so the fields show, and count, only with the closed passes.
      from: activeOnly ? undefined : from || undefined,
      to: activeOnly ? undefined : to || undefined,
      search: search || undefined,
      page,
    }),
  );
  const today = todayIso();

  const close = useMutation({
    mutationFn: ({ pass, action }: { pass: VisitorPassDto; action: 'checkout' | 'revoke' }) =>
      api.post(`/api/v1/front-office/visitor-passes/${pass.id}/${action}`),
    onSuccess: (_, { action }) => {
      setRevoking(null);
      notify.success(action === 'checkout' ? 'Visitor checked out' : 'Pass revoked');
      void queryClient.invalidateQueries({ queryKey: ['front-office'] });
    },
    onError: (error) => notify.error(error, 'Could not update the pass'),
  });

  const print = (pass: VisitorPassDto) =>
    void printPass(pass, letterhead).catch((error: unknown) => notify.error(error, 'Printing failed'));

  return (
    <Page>
      <PageHeader
        title="Visitor and attendant passes"
        subtitle="Who is let in: patients' visitors, people who come to meet the management, and repair work."
        actions={
          <>
            <Button icon={<WrenchRegular />} onClick={() => setRecording(true)}>
              Management or repair visit
            </Button>
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setIssuing(true)}>
              Issue pass
            </Button>
          </>
        }
      />
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 260px' }}>
              <SearchBox
                value={term}
                onChange={(_, d) => setTerm(d.value)}
                placeholder="Pass number, visitor or an attendant's Aadhaar"
              />
            </Field>
            <Field label="Kind">
              <Select
                value={kind}
                onChange={(_, d) => {
                  setKind(d.value as VisitorKind | '');
                  setPage(1);
                }}
              >
                <option value="">All</option>
                {VISITOR_KINDS.map((k) => (
                  <option key={k.value} value={k.value}>
                    {k.label}
                  </option>
                ))}
              </Select>
            </Field>
            {!activeOnly && (
              <>
                <Field label="Came in from">
                  <Input
                    type="date"
                    value={from}
                    max={to || today}
                    onChange={(_, d) => {
                      setFrom(d.value);
                      setPage(1);
                    }}
                  />
                </Field>
                <Field label="Came in until">
                  <Input
                    type="date"
                    value={to}
                    min={from || undefined}
                    max={today}
                    onChange={(_, d) => {
                      setTo(d.value);
                      setPage(1);
                    }}
                  />
                </Field>
              </>
            )}
            <Switch
              checked={activeOnly}
              onChange={(_, d) => {
                setActiveOnly(d.checked);
                setPage(1);
              }}
              label="Active passes only"
            />
          </FilterBar>
        </div>
        <DataTable
          ariaLabel="Visitor passes"
          rows={passes.data?.items}
          loading={passes.isLoading}
          error={passes.error}
          onRetry={() => void passes.refetch()}
          getRowId={(p) => p.id}
          columns={[
            { key: 'number', header: 'Pass', width: 130, render: (p) => <Text font="monospace">{p.passNumber}</Text> },
            {
              key: 'visitor',
              header: 'Visitor',
              wrap: true,
              // Attendant or visitor under the name: as columns of their own, Kind and Ward / bed made the table too wide
              // at 1280x720, and Status covered the time in Valid until (PC re-check of 76730216, 20 Dec 2026).
              render: (p) => (
                <span>
                  <Text weight="semibold">{p.visitorName}</Text>
                  <Caption1 block>
                    {passKindLabel(p)}
                    {p.organisation && `, ${p.organisation}`}
                  </Caption1>
                  {p.aadhaarInFull && p.idProofLast4 && (
                    <Caption1 block>
                      Aadhaar {maskedAadhaar(p.idProofLast4)}{' '}
                      <OpenAadhaarButton path={openPath.visitorPass(p.id)} whose={p.visitorName} />
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'patient',
              header: 'Visiting, place',
              // Read whole, with the UHID never cut (PC re-check, 19 Dec 2026).
              wrap: true,
              priority: 'low',
              render: (p) =>
                p.kind !== 'Patient' ? (
                  <HospitalVisitCell pass={p} />
                ) : p.patientName ? (
                  <span>
                    {p.patientName} (<WholeText>{p.patientUhid}</WholeText>)
                    {p.location && <Caption1 block>{p.location}</Caption1>}
                  </span>
                ) : (
                  (p.location ?? '—')
                ),
            },
            // The time a pass ends is read whole: it read "20 Dec 202… am" at 1280x720 (19 Dec 2026).
            {
              key: 'until',
              header: 'Valid until',
              width: 110,
              fitContent: true,
              render: (p) => formatDateTime(p.validUntil),
            },
            { key: 'status', header: 'Status', render: (p) => <StatusBadge status={p.status} /> },
          ]}
          rowActions={(p) => (
            <span style={{ display: 'inline-flex', gap: 4 }}>
              <Button
                size="small"
                appearance="subtle"
                icon={<PrintRegular />}
                aria-label="Print pass"
                onClick={() => print(p)}
              />
              {p.kind !== 'Patient' && (
                <Button
                  size="small"
                  appearance="subtle"
                  icon={<InfoRegular />}
                  aria-label="Visit details"
                  onClick={() => setDetails(p)}
                />
              )}
              {canRecordRepair(p) && (
                <Button size="small" icon={<WrenchRegular />} onClick={() => setRepairing(p)}>
                  Work done
                </Button>
              )}
              {p.status === 'Active' && (
                <>
                  {p.kind !== 'Repair' && (
                    <Button
                      size="small"
                      icon={<DoorArrowRightRegular />}
                      onClick={() => close.mutate({ pass: p, action: 'checkout' })}
                    >
                      Check out
                    </Button>
                  )}
                  <Button
                    size="small"
                    appearance="subtle"
                    icon={<ProhibitedRegular />}
                    aria-label="Revoke pass"
                    onClick={() => setRevoking(p)}
                  />
                </>
              )}
            </span>
          )}
          emptyTitle={activeOnly ? 'No active passes' : 'No passes found'}
          page={page}
          pageSize={25}
          totalCount={passes.data?.totalCount}
          onPageChange={setPage}
          size="small"
        />
      </Section>

      {issuing && (
        <IssuePassDialog
          onClose={() => setIssuing(false)}
          onIssued={(pass) => {
            setIssuing(false);
            print(pass);
          }}
        />
      )}
      {recording && (
        <RecordHospitalVisitDialog
          onClose={() => setRecording(false)}
          onRecorded={(pass) => {
            setRecording(false);
            print(pass);
          }}
        />
      )}
      {repairing && <RepairDoneDialog pass={repairing} onClose={() => setRepairing(null)} />}
      {details && <HospitalVisitDetailsDialog pass={details} onClose={() => setDetails(null)} />}
      <ConfirmDialog
        open={revoking !== null}
        title="Revoke this pass?"
        confirmLabel="Revoke"
        destructive
        busy={close.isPending}
        onConfirm={() => revoking && close.mutate({ pass: revoking, action: 'revoke' })}
        onCancel={() => setRevoking(null)}
      >
        {revoking?.visitorName} will no longer be allowed {revoking?.kind === 'Patient' ? 'into the ward' : 'in'} with
        pass {revoking?.passNumber}.
      </ConfirmDialog>
    </Page>
  );
}

/** Whom a management visitor came to meet and why, or what a repair is, where, and what was done. */
function HospitalVisitCell({ pass }: { pass: VisitorPassDto }) {
  if (pass.kind === 'Management') {
    return (
      <span>
        {pass.personToMeet}
        <Caption1 block>{[pass.purpose, pass.location].filter(Boolean).join(', ')}</Caption1>
      </span>
    );
  }
  return (
    <span>
      {[pass.purpose, pass.location].filter(Boolean).join(', ')}
      {pass.workDone && (
        <Caption1 block>
          {pass.workFinished ? 'Finished' : 'Not finished'}: {pass.workDone}
        </Caption1>
      )}
    </span>
  );
}

function IssuePassDialog({ onClose, onIssued }: { onClose: () => void; onIssued: (pass: VisitorPassDto) => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [patient, setPatient] = useState<PickedPatient | null>(null);
  const [visitorName, setVisitorName] = useState('');
  const [phone, setPhone] = useState('');
  const [relation, setRelation] = useState('');
  const [idProofType, setIdProofType] = useState('');
  const [idProofNumber, setIdProofNumber] = useState('');
  const [purpose, setPurpose] = useState('');
  const [location, setLocation] = useState('');
  const [isAttendant, setIsAttendant] = useState(false);
  const [validHours, setValidHours] = useState(4);
  const [aadhaarConsent, setAadhaarConsent] = useState(false);

  const phoneInvalid = phone.trim() !== '' && normalizePhone(phone) === null;
  // An attendant's Aadhaar number is the one ID number kept in full, with their agreement (server `KeepsAadhaar`).
  const keepsAadhaar = isAttendant && idProofType === 'Aadhaar' && idProofNumber.trim() !== '';
  const aadhaarInvalid = keepsAadhaar && !isValidAadhaar(idProofNumber);

  const issue = useMutation({
    mutationFn: async (): Promise<VisitorPassDto> => {
      const body: IssueVisitorPassRequest = {
        patientId: patient?.id ?? null,
        visitorName: visitorName.trim(),
        phone: phone.trim() || null,
        relation: relation.trim() || null,
        idProofType: idProofType || null,
        idProofNumber: idProofNumber.trim() || null,
        purpose: purpose.trim() || null,
        location: location.trim() || null,
        isAttendant,
        validHours,
        aadhaarConsent: keepsAadhaar && aadhaarConsent,
      };
      const created = await api.post<{ id: string; passNumber: string; validUntil: string }>(
        '/api/v1/front-office/visitor-passes',
        body,
      );
      // The server returns the identifiers; the rest of the printable pass comes from what was entered.
      return {
        id: created.id,
        passNumber: created.passNumber,
        patientId: body.patientId,
        patientName: patient?.fullName ?? null,
        patientUhid: patient?.uhid ?? null,
        visitorName: body.visitorName,
        phone: body.phone,
        relation: body.relation,
        idProofType: body.idProofType,
        idProofLast4: null,
        purpose: body.purpose,
        location: body.location,
        isAttendant: body.isAttendant,
        validFrom: new Date().toISOString(),
        validUntil: created.validUntil,
        status: 'Active',
        checkedOutAt: null,
        kind: 'Patient',
        organisation: null,
        personToMeet: null,
        workDone: null,
        workFinished: null,
        issuedBy: null,
      };
    },
    onSuccess: (pass) => {
      notify.success('Pass issued', pass.passNumber);
      void queryClient.invalidateQueries({ queryKey: ['front-office'] });
      onIssued(pass);
    },
    onError: (error) => notify.error(error, 'Could not issue the pass'),
  });

  const guard = useUnsavedChanges({
    dirty: useValuesChanged({
      patient,
      visitorName,
      phone,
      relation,
      idProofType,
      idProofNumber,
      purpose,
      location,
      isAttendant,
      validHours,
      aadhaarConsent,
    }),
    busy: issue.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <DialogBody>
          <DialogTitle>Issue visitor pass</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <PatientPicker
              value={patient}
              onChange={setPatient}
              label="Patient being visited"
              hint="Optional for general visitors"
            />
            <FormGrid columns={2}>
              <Field label="Visitor name" required>
                <Input value={visitorName} onChange={(_, d) => setVisitorName(d.value)} autoFocus />
              </Field>
              <Field
                label="Phone"
                validationMessage={phoneInvalid ? 'Enter a valid phone number.' : undefined}
                validationState={phoneInvalid ? 'error' : 'none'}
              >
                <Input type="tel" value={phone} onChange={(_, d) => setPhone(d.value)} />
              </Field>
              <Field label="Relation to patient">
                <Input value={relation} onChange={(_, d) => setRelation(d.value)} placeholder="e.g. Son" />
              </Field>
              <Field label="Ward / bed">
                <Input value={location} onChange={(_, d) => setLocation(d.value)} placeholder="e.g. Ward 3, bed 12" />
              </Field>
              <Field label="ID proof">
                <Select value={idProofType} onChange={(_, d) => setIdProofType(d.value)}>
                  <option value="">None</option>
                  {ID_PROOFS.map((p) => (
                    <option key={p} value={p}>
                      {p}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field
                label="ID number"
                hint={
                  isAttendant && idProofType === 'Aadhaar'
                    ? 'Optional. Kept encrypted; staff see the last 4 digits'
                    : 'Only the last 4 characters are kept'
                }
                validationMessage={aadhaarInvalid ? AADHAAR_INVALID : undefined}
                validationState={aadhaarInvalid ? 'error' : 'none'}
              >
                <Input value={idProofNumber} onChange={(_, d) => setIdProofNumber(d.value)} disabled={!idProofType} />
              </Field>
              <Field label="Purpose">
                <Input value={purpose} onChange={(_, d) => setPurpose(d.value)} />
              </Field>
              <Field label="Valid for">
                <Select value={String(validHours)} onChange={(_, d) => setValidHours(Number(d.value))}>
                  {[2, 4, 8, 12, 24, 48, 72, 168].map((h) => (
                    <option key={h} value={h}>
                      {h < 24 ? `${h} hours` : `${h / 24} day${h > 24 ? 's' : ''}`}
                    </option>
                  ))}
                </Select>
              </Field>
            </FormGrid>
            <Switch
              checked={isAttendant}
              onChange={(_, d) => {
                setIsAttendant(d.checked);
                setValidHours(d.checked ? 24 : 4);
              }}
              label="Attendant (stays with the in-patient)"
            />
            {keepsAadhaar && (
              <Checkbox
                checked={aadhaarConsent}
                onChange={(_, d) => setAadhaarConsent(d.checked === true)}
                label={AADHAAR_CONSENT_LABEL}
              />
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={
                !visitorName.trim() ||
                phoneInvalid ||
                aadhaarInvalid ||
                (keepsAadhaar && !aadhaarConsent) ||
                issue.isPending
              }
              onClick={() => issue.mutate()}
            >
              Issue and print
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
