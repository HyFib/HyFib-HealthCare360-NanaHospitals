import { Button, Caption1, makeStyles, MessageBar, MessageBarBody, Text, tokens } from '@fluentui/react-components';
import { formatDateTime, useRealtimeEvent, useSession } from '@hc360/core';
import { ErrorState, LoadingState, Section, StatusBadge, useNotify, type StatusTone } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { journeyKeys, journeyQueries } from './journeys';
import {
  OUTPATIENT_STEP_LABEL,
  OUTPATIENT_STEP_STATUS_LABEL,
  OVERRIDE_REASON_MIN,
  outpatientStepApi,
  outpatientStepKeys,
  outpatientStepQueries,
  VITALS_NOT_TAKEN_REASON_MIN,
  type OutpatientStep,
  type OutpatientStepStatus,
  type VisitJourneyDto,
  type VisitJourneyStepDto,
} from './outpatientSteps';

const useStyles = makeStyles({
  steps: { listStyleType: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: '12px' },
  step: { display: 'flex', flexDirection: 'column', gap: '4px', minWidth: 0, overflowWrap: 'anywhere' },
  heading: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '4px 8px' },
  actions: { display: 'flex', flexWrap: 'wrap', gap: '8px' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const STATUS_TONE: Record<OutpatientStepStatus, StatusTone> = {
  Pending: 'warning',
  Done: 'success',
  Overridden: 'severe',
  NotApplicable: 'subtle',
};

type Dialog = { kind: 'vitals' } | { kind: 'no-medicines' } | { kind: 'override'; step: OutpatientStep };

/**
 * The steps of the patient's current out-patient visit, on their page (SRS 2.3.D): check-in, vital signs, the
 * consultation's outcome, the pharmacy and both bills, each done, pending, overridden or not needed, with who did it and
 * when. Where a step is pending it offers what lets it go on: why the vitals were not taken (a nurse or doctor), "no
 * medicines prescribed" (the doctor), and the hospital administrator's override with a reason. For staff who see visits;
 * shown while the patient has an out-patient visit in progress.
 */
export function OutpatientStepsCard({ patientId }: { patientId: string }) {
  const canRead = usePermission('visits.read');
  const journeys = useQuery({ ...journeyQueries.forPatient(patientId), enabled: canRead });
  const visit = journeys.data?.outpatient;
  return canRead && visit?.status === 'Active' ? <VisitSteps visitId={visit.id} patientId={patientId} /> : null;
}

function VisitSteps({ visitId, patientId }: { visitId: string; patientId: string }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const journey = useQuery(outpatientStepQueries.forVisit(visitId));
  const canRecordVitals = usePermission('clinical.vitals.record');
  const canConclude = usePermission('clinical.prescriptions.sign');
  const canOverride = usePermission('visits.journey.override');
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const facilityId = useSession((s) => s.user?.facilityId);

  useRealtimeEvent(facilityId ? `facility:${facilityId}` : null, 'visits.changed', () => {
    void queryClient.invalidateQueries({ queryKey: outpatientStepKeys.visit(visitId) });
  });

  const done = (title: string) => {
    notify.success(title);
    setDialog(null);
    void queryClient.invalidateQueries({ queryKey: outpatientStepKeys.visit(visitId) });
    void queryClient.invalidateQueries({ queryKey: journeyKeys.patient(patientId) });
  };
  const act = useMutation({
    mutationFn: ({ action, text }: { action: Dialog; text: string }) =>
      action.kind === 'vitals'
        ? outpatientStepApi.vitalsNotTaken(visitId, text)
        : action.kind === 'no-medicines'
          ? outpatientStepApi.noMedicines(visitId, text || null)
          : outpatientStepApi.override(visitId, action.step, text),
    onSuccess: (_, { action }) =>
      done(
        action.kind === 'vitals'
          ? 'Recorded why the vital signs were not taken'
          : action.kind === 'no-medicines'
            ? 'Recorded that no medicines were prescribed'
            : `${OUTPATIENT_STEP_LABEL[action.step]} overridden`,
      ),
  });
  const open = (next: Dialog) => {
    act.reset();
    setDialog(next);
  };

  const data = journey.data;
  return (
    <Section
      title={data ? `Out-patient steps · ${data.visitNumber}` : 'Out-patient steps'}
      description="Each step of the visit in order. Where the steps are mandatory, a step is refused until the one before it is done."
    >
      {journey.isLoading ? (
        <LoadingState label="Loading the visit's steps…" />
      ) : journey.error ? (
        <ErrorState error={journey.error} onRetry={() => void journey.refetch()} />
      ) : data ? (
        <>
          {!data.mandatory && (
            <MessageBar intent="info">
              <MessageBarBody>
                The steps are not mandatory at this facility: they are shown, and nothing is refused.
              </MessageBarBody>
            </MessageBar>
          )}
          <ol className={styles.steps} aria-label={`Steps of visit ${data.visitNumber}`}>
            {data.steps.map((step) => (
              <li key={step.step} className={styles.step}>
                <div className={styles.heading}>
                  <Text weight="semibold">{OUTPATIENT_STEP_LABEL[step.step]}</Text>
                  <StatusBadge
                    status={step.status}
                    tone={STATUS_TONE[step.status]}
                    label={data.currentStep === step.step ? 'Current step' : OUTPATIENT_STEP_STATUS_LABEL[step.status]}
                  />
                </div>
                <Text size={200}>{step.summary}</Text>
                <StepDetail step={step} />
                {step.status === 'Pending' && data.mandatory && (
                  <div className={styles.actions}>
                    {step.step === 'Vitals' && canRecordVitals && (
                      <Button size="small" onClick={() => open({ kind: 'vitals' })}>
                        Vital signs not taken…
                      </Button>
                    )}
                    {step.step === 'Consultation' && canConclude && (
                      <Button size="small" onClick={() => open({ kind: 'no-medicines' })}>
                        No medicines prescribed…
                      </Button>
                    )}
                    {step.step !== 'CheckIn' && canOverride && (
                      <Button size="small" onClick={() => open({ kind: 'override', step: step.step })}>
                        Override…
                      </Button>
                    )}
                  </div>
                )}
              </li>
            ))}
          </ol>
        </>
      ) : null}
      {data && dialog && <StepDialog journey={data} dialog={dialog} act={act} onClose={() => setDialog(null)} />}
    </Section>
  );
}

/** Who did the step and when, or who let it go, why and what was pending. */
function StepDetail({ step }: { step: VisitJourneyStepDto }) {
  const styles = useStyles();
  if (step.override) {
    return (
      <Caption1 className={styles.muted}>
        Overridden by {step.override.byName ?? 'an administrator'} on {formatDateTime(step.override.at)}:{' '}
        {step.override.reason}. It was pending: {step.override.pending}
      </Caption1>
    );
  }
  if (step.status === 'Done' && (step.byName || step.at)) {
    return (
      <Caption1 className={styles.muted}>
        {[step.byName, step.at ? formatDateTime(step.at) : null].filter(Boolean).join(' · ')}
      </Caption1>
    );
  }
  return null;
}

function StepDialog({
  journey,
  dialog,
  act,
  onClose,
}: {
  journey: VisitJourneyDto;
  dialog: Dialog;
  act: {
    isPending: boolean;
    error: unknown;
    mutate: (variables: { action: Dialog; text: string }) => void;
  };
  onClose: () => void;
}) {
  const submit = (text: string) => act.mutate({ action: dialog, text });
  if (dialog.kind === 'vitals') {
    return (
      <ReasonDialog
        title={`Vital signs not taken for visit ${journey.visitNumber}`}
        confirmLabel="Record"
        minLength={VITALS_NOT_TAKEN_REASON_MIN}
        placeholder="e.g. The patient refused, the BP apparatus is out of order"
        busy={act.isPending}
        error={act.error}
        onSubmit={submit}
        onClose={onClose}
      >
        Why the vital signs were not taken stands for them: the doctor may start the consultation. It is kept on the
        visit and audited.
      </ReasonDialog>
    );
  }
  if (dialog.kind === 'no-medicines') {
    return (
      <ReasonDialog
        title={`No medicines prescribed for visit ${journey.visitNumber}`}
        label="What was advised instead"
        confirmLabel="Record"
        optional
        maxLength={500}
        placeholder="e.g. Advice and review in a week"
        busy={act.isPending}
        error={act.error}
        onSubmit={submit}
        onClose={onClose}
      >
        The consultation ends without a prescription: the doctor may finish it, and the visit needs nothing from the
        pharmacy.
      </ReasonDialog>
    );
  }
  const pending = journey.steps.find((s) => s.step === dialog.step);
  return (
    <ReasonDialog
      title={`Override ${OUTPATIENT_STEP_LABEL[dialog.step].toLowerCase()} of visit ${journey.visitNumber}`}
      confirmLabel="Override"
      destructive
      minLength={OVERRIDE_REASON_MIN}
      maxLength={500}
      placeholder="e.g. The patient pays tomorrow, on the superintendent's word"
      busy={act.isPending}
      error={act.error}
      onSubmit={submit}
      onClose={onClose}
    >
      {pending?.summary} Letting the step go is recorded on the visit with your name and reason, and audited as
      critical.
    </ReasonDialog>
  );
}
