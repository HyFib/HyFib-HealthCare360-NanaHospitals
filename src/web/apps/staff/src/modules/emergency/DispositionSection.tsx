import {
  Button,
  Caption1,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Radio,
  RadioGroup,
  Select,
  Text,
  Textarea,
} from '@fluentui/react-components';
import { formatDateTime } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { PendingGrantNotice } from '@/modules/admin/PendingGrantNotice';
import { errorMessage } from '@/modules/lab/common/errors';
import { localToIso } from '@/modules/quality/downtimeApi';
import { AgainstAdviceFields } from '@/modules/witness/AgainstAdviceFields';
import {
  AGAINST_ADVICE_SIGNATORY_LABEL,
  againstAdviceMissing,
  againstAdviceRequest,
  EMPTY_AGAINST_ADVICE,
  type AgainstAdviceState,
  useDoctorSignedIn,
} from '@/modules/witness/againstAdvice';
import {
  CERTIFICATE_TIME_TOLERANCE_MINUTES,
  DISPOSITION_LABELS,
  erApi,
  erKeys,
  isApprovalRequest,
  MINIMUM_OVERRIDE_REASON,
  type EmergencyCase,
  type EmergencyDisposition,
  type ErDeparture,
  type ErPoliceIntimation,
} from './api';

/** How a death without a confirmed certificate goes: with the certificate, pending the post-mortem, or the emergency override. */
type CertificatePath = 'certificate' | 'postmortem' | 'override';

/** Who decides a closing that waits, and what holds until then. */
const DECIDES: Record<'Died' | 'Absconded', string> = {
  Died: 'A second doctor who confirms death certificates decides it; until then the patient stays on the board.',
  Absconded:
    'Another doctor of the department decides it; until then the patient stays on the board. If the patient comes back, withdraw the request.',
};

/** A minute, in milliseconds. */
const MINUTE = 60_000;

/** How far before the arrival a police intimation typed to the minute may fall (server `ErPoliceIntimation.Check`). */
const POLICE_BEFORE_ARRIVAL_MINUTES = 5;

/**
 * The doctor's decision of where an emergency patient goes (the case's Doctor tab): discharged, admitted, referred, LAMA
 * with its witnessed declaration, absconded or died (wave 3). A death goes with the declared time of death and closes at
 * once only with the patient's death certificate a second doctor confirmed; without one, a medico-legal death whose
 * post-mortem is pending, or any other through the emergency override (the clinical reason), is asked for and a second
 * doctor decides. An abscondence is asked for and another doctor of the department decides. A medico-legal case is
 * reported to the police first, unless the MLC register records the intimation. While a closing waits, the case says so.
 * The time of death and the police's time are typed by the doctor, never filled in: nobody declares a time by leaving the
 * form as it opened. With a certificate, the time declared agrees with the certificate's; a certificate naming a ward stay
 * closes the case no way until it is corrected.
 */
export function DispositionSection({ c, canDecide }: { c: EmergencyCase; canDecide: boolean }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [disposition, setDisposition] = useState<EmergencyDisposition>('Discharged');
  const [notes, setNotes] = useState('');
  const [referredTo, setReferredTo] = useState('');
  const [againstAdvice, setAgainstAdvice] = useState<AgainstAdviceState>(EMPTY_AGAINST_ADVICE);
  const [diedAt, setDiedAt] = useState('');
  const [path, setPath] = useState<CertificatePath>('certificate');
  const [overrideReason, setOverrideReason] = useState('');
  const [policeStation, setPoliceStation] = useState(c.mlc?.policeStation ?? '');
  const [policeAt, setPoliceAt] = useState('');
  const [informedBy, setInformedBy] = useState('');
  const [policeReference, setPoliceReference] = useState('');
  const [declarationProblem, setDeclarationProblem] = useState<string | null>(null);
  const doctorSignedIn = useDoctorSignedIn();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: erKeys.all });
  const seen = useMutation({ mutationFn: () => erApi.seen(c.id, c.version), onSuccess: refresh });

  const died = disposition === 'Died';
  const departing = died || disposition === 'Absconded';
  const medicoLegal = c.isMlc === true || c.mlc != null;
  const registerIntimated = c.mlc?.intimatedAt != null;
  const needsPolice = departing && medicoLegal && !registerIntimated;
  const certificate = c.deathCertificate ?? null;
  const certified = certificate?.settled === true;
  // A certificate naming a stay on the ward is that stay's: the server refuses the case with it and through the override.
  const otherStay = certificate?.otherStay === true;
  // The post-mortem path is a medico-legal death's with no certificate at all; one not yet confirmed waits, or the override.
  const canWaitForPostMortem = medicoLegal && !certificate;
  const chosenPath: CertificatePath =
    certified || otherStay || (path === 'postmortem' && !canWaitForPostMortem) ? 'certificate' : path;
  const asksApproval = disposition === 'Absconded' || (died && chosenPath !== 'certificate');
  // Waiting for the certificate records nothing now: the case is closed here once a second doctor confirms it.
  const waitsForCertificate = died && !certified && chosenPath === 'certificate';

  const police = (): ErPoliceIntimation => ({
    policeStation: policeStation.trim(),
    intimatedAt: localToIso(policeAt) ?? '',
    informedBy: informedBy.trim(),
    reference: policeReference.trim() || null,
  });
  const dispose = useMutation({
    mutationFn: () =>
      erApi.dispose(c.id, {
        disposition,
        notes: notes.trim() || null,
        referredTo: referredTo.trim() || null,
        version: c.version,
        againstAdvice: disposition === 'Lama' ? againstAdviceRequest(againstAdvice) : null,
        diedAt: died ? localToIso(diedAt) : null,
        certificatePendingPostMortem: died && chosenPath === 'postmortem',
        overrideReason: died && chosenPath === 'override' ? overrideReason.trim() : null,
        policeIntimation: needsPolice ? police() : null,
      }),
    onSuccess: (result) => {
      if (isApprovalRequest(result)) {
        notify.success('Asked for approval', died ? DECIDES.Died : DECIDES.Absconded);
      } else {
        notify.success('Disposition recorded', 'The patient is off the board and the emergency visit is closed.');
      }
      refresh();
    },
  });

  // What the server will refuse, said before it is sent: LAMA's declaration (maker-checker, slice 8), and a death's or an
  // abscondence's time, reason and police intimation (wave 3).
  const problem = (): string | null => {
    if (disposition === 'Lama') {
      return againstAdviceMissing(againstAdvice, doctorSignedIn);
    }
    const declared = localToIso(diedAt);
    if (died && !declared) {
      return 'Enter the time of death as declared.';
    }
    if (
      died &&
      declared &&
      certificate &&
      Math.abs(Date.parse(declared) - Date.parse(certificate.diedAt)) > CERTIFICATE_TIME_TOLERANCE_MINUTES * MINUTE
    ) {
      return `The time of death declared does not agree with the one on death certificate ${certificate.serialNumber} (${formatDateTime(certificate.diedAt)}): they may differ by ${CERTIFICATE_TIME_TOLERANCE_MINUTES} minutes at most. Correct the time declared, or the certificate.`;
    }
    if (died && chosenPath === 'override' && overrideReason.trim().length < MINIMUM_OVERRIDE_REASON) {
      return `Give the clinical reason for closing the death without its certificate (at least ${MINIMUM_OVERRIDE_REASON} characters).`;
    }
    const told = localToIso(policeAt);
    if (needsPolice && (!policeStation.trim() || !told || !informedBy.trim())) {
      return 'A medico-legal case: record the police station, when the police were told and who informed them, before the case is closed.';
    }
    if (needsPolice && told && Date.parse(told) < Date.parse(c.arrivedAt) - POLICE_BEFORE_ARRIVAL_MINUTES * MINUTE) {
      return `The police are told of this patient after they arrived (${formatDateTime(c.arrivedAt)}): check the date and time they were told.`;
    }
    return null;
  };
  const record = () => {
    const missing = problem();
    setDeclarationProblem(missing);
    if (!missing) {
      dispose.mutate();
    }
  };

  const waiting = c.pendingDisposition && (
    <PendingGrantNotice
      approvalId={c.pendingDisposition.approvalId}
      what={c.pendingDisposition.summary}
      requestedBy={c.pendingDisposition.requestedBy}
      requestedAt={c.pendingDisposition.requestedAt}
      decides={DECIDES[c.pendingDisposition.disposition === 'Absconded' ? 'Absconded' : 'Died']}
    />
  );

  if (c.disposition) {
    return (
      <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
        <Text>
          {DISPOSITION_LABELS[c.disposition]} by {c.disposedByName} at {formatDateTime(c.disposedAt!)}
          {c.referredTo ? ` to ${c.referredTo}` : ''}
          {c.dispositionNotes ? `: ${c.dispositionNotes}` : ''}
          {c.againstAdvice
            ? `. ${AGAINST_ADVICE_SIGNATORY_LABEL[c.againstAdvice.signedBy]}${c.againstAdvice.signatoryName ? ` (${c.againstAdvice.signatoryName}, ${c.againstAdvice.relationship})` : ''}; risks explained by ${c.againstAdvice.doctorName}; witnessed by ${c.againstAdvice.witnessName}.`
            : ''}
        </Text>
        {c.departure && <DepartureSummary departure={c.departure} />}
      </div>
    );
  }
  if (!canDecide) {
    return (
      <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
        {waiting}
        <Caption1>{c.doctorName ? `Seen by ${c.doctorName}.` : 'Not yet seen by a doctor.'}</Caption1>
      </div>
    );
  }
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
      {waiting}
      {!c.doctorSeenAt && (
        <Button style={{ alignSelf: 'flex-start' }} disabled={seen.isPending} onClick={() => seen.mutate()}>
          I am seeing this patient
        </Button>
      )}
      <Field label="Disposition">
        <Select
          value={disposition}
          onChange={(_, d) => {
            setDisposition(d.value as EmergencyDisposition);
            setDeclarationProblem(null);
          }}
        >
          {Object.entries(DISPOSITION_LABELS).map(([value, label]) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </Select>
      </Field>
      {disposition === 'ReferredOut' && (
        <Field label="Referred to" required>
          <Input value={referredTo} maxLength={200} onChange={(_, d) => setReferredTo(d.value)} />
        </Field>
      )}
      {died && (
        <>
          <Field
            label="Time of death (as declared)"
            required
            hint={
              certificate && !otherStay
                ? `The certificate says ${formatDateTime(certificate.diedAt)}; the time declared agrees with it within ${CERTIFICATE_TIME_TOLERANCE_MINUTES} minutes.`
                : undefined
            }
          >
            <Input type="datetime-local" value={diedAt} onChange={(_, d) => setDiedAt(d.value)} />
          </Field>
          <MessageBar intent={certified ? 'success' : 'warning'} layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>
                {certificate
                  ? otherStay
                    ? `Death certificate ${certificate.serialNumber} names a stay on the ward`
                    : certified
                      ? `Death certificate ${certificate.serialNumber} confirmed`
                      : `Death certificate ${certificate.serialNumber} not yet confirmed`
                  : 'No death certificate yet'}
              </MessageBarTitle>
              {certificate
                ? certificate.status
                : 'The case closes at once with the death certificate (MCCD, Form 4) once a second doctor confirms it.'}
            </MessageBarBody>
          </MessageBar>
          {!certified && !otherStay && (
            <Field label="Without a confirmed death certificate">
              <RadioGroup value={chosenPath} onChange={(_, d) => setPath(d.value as CertificatePath)}>
                <Radio value="certificate" label="Wait for the certificate: close the case once it is confirmed" />
                {canWaitForPostMortem && (
                  <Radio
                    value="postmortem"
                    label="Medico-legal: the certificate waits for the post-mortem (a second doctor approves)"
                  />
                )}
                <Radio
                  value="override"
                  label="Close without the certificate: emergency override (your clinical reason; a second doctor approves)"
                />
              </RadioGroup>
            </Field>
          )}
          {waitsForCertificate &&
            (otherStay ? (
              <Caption1>
                Nothing is recorded now: correct the death certificate (it names a stay on the ward, not this emergency
                visit), or close the stay it names. Until then the patient stays on the board.
              </Caption1>
            ) : (
              <Caption1>
                Nothing is recorded now: certify the cause of death (MCCD, Form 4), and close the case here once a
                second doctor confirms it. Until then the patient stays on the board.
              </Caption1>
            ))}
          {chosenPath === 'override' && (
            <Field
              label="Clinical reason for closing without the certificate"
              required
              hint={`At least ${MINIMUM_OVERRIDE_REASON} characters. It is recorded on the audit trail and the case shows its certificate pending.`}
            >
              <Textarea value={overrideReason} maxLength={500} onChange={(_, d) => setOverrideReason(d.value)} />
            </Field>
          )}
        </>
      )}
      {disposition === 'Absconded' && <Caption1>{DECIDES.Absconded}</Caption1>}
      {departing && medicoLegal && registerIntimated && (
        <Caption1>
          Medico-legal case: the police intimation in the MLC register is used ({c.mlc!.policeStation},{' '}
          {formatDateTime(c.mlc!.intimatedAt!)}, received by {c.mlc!.receivedBy}).
        </Caption1>
      )}
      {needsPolice && (
        <>
          <Caption1>Medico-legal case: tell the police first, and record it here.</Caption1>
          <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
            <Field label="Police station" required>
              <Input value={policeStation} maxLength={200} onChange={(_, d) => setPoliceStation(d.value)} />
            </Field>
            <Field label="Police told at" required>
              <Input type="datetime-local" value={policeAt} onChange={(_, d) => setPoliceAt(d.value)} />
            </Field>
            <Field label="Who informed them" required hint="And the officer who took it, if known.">
              <Input value={informedBy} maxLength={200} onChange={(_, d) => setInformedBy(d.value)} />
            </Field>
            <Field label="Reference (GD/DD entry)">
              <Input value={policeReference} maxLength={100} onChange={(_, d) => setPoliceReference(d.value)} />
            </Field>
          </div>
        </>
      )}
      <Field
        label="Notes"
        required={disposition === 'Lama' || departing}
        hint={
          disposition === 'Admitted'
            ? 'Then admit the patient from the bed board; the stay goes on as its own visit.'
            : died
              ? 'The cause of death as declared, and who declared it.'
              : undefined
        }
      >
        <Textarea value={notes} maxLength={1000} onChange={(_, d) => setNotes(d.value)} />
      </Field>
      {disposition === 'Lama' && (
        <AgainstAdviceFields
          value={againstAdvice}
          onChange={(next) => {
            setAgainstAdvice(next);
            setDeclarationProblem(null);
          }}
          patientId={c.patientId}
          witnessPurpose="er.lama"
          witnessWho="a nurse or doctor of the department"
        />
      )}
      {declarationProblem && (
        <MessageBar intent="error">
          <MessageBarBody>{declarationProblem}</MessageBarBody>
        </MessageBar>
      )}
      {dispose.error && (
        <MessageBar intent="error">
          <MessageBarBody>{errorMessage(dispose.error, 'The disposition could not be recorded.')}</MessageBarBody>
        </MessageBar>
      )}
      <Button
        appearance="primary"
        style={{ alignSelf: 'flex-start' }}
        disabled={dispose.isPending || waitsForCertificate}
        onClick={record}
      >
        {asksApproval ? 'Ask for approval' : 'Record disposition'}
      </Button>
    </div>
  );
}

/** How a death or an abscondence closed the case: the time of death and the certificate, the police told, who approved. */
function DepartureSummary({ departure: d }: { departure: ErDeparture }) {
  const certificate = d.deathCertificateNumber
    ? `death certificate ${d.deathCertificateNumber}`
    : d.certificatePendingPostMortem
      ? 'death certificate pending: the cause of death waits for the post-mortem'
      : d.certificateOverrideReason
        ? `death certificate pending: closed through the emergency override (${d.certificateOverrideReason})`
        : null;
  return (
    <>
      {d.diedAt && (
        <Caption1>
          Time of death {formatDateTime(d.diedAt)}
          {certificate ? `; ${certificate}.` : '.'}
        </Caption1>
      )}
      {d.policeIntimation && (
        <Caption1>
          Police told: {d.policeIntimation.policeStation}, {formatDateTime(d.policeIntimation.intimatedAt)}, informed by{' '}
          {d.policeIntimation.informedBy}
          {d.policeIntimation.reference ? `, ref. ${d.policeIntimation.reference}` : ''}.
        </Caption1>
      )}
      {d.approvedBy && <Caption1>Approved by {d.approvedBy}.</Caption1>}
    </>
  );
}
