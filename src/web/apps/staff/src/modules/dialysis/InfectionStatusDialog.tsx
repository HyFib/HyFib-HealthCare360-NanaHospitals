import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Radio,
  RadioGroup,
  Spinner,
  Textarea,
} from '@fluentui/react-components';
import { formatDateOnly } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ActionError } from '@/modules/ot/shared/feedback';
import {
  dialysisApi,
  dialysisKeys,
  dialysisQueries,
  SERO_STATUSES,
  type DialysisProfileDto,
  type SeroStatus,
} from './api';
import { seroLabel } from './labels';
import { infectionStatusWaits, infectionTested, isRescreening } from './logic';

/**
 * Changing a dialysis patient's infection status (maker-checker, slice 15): only on a verified HBsAg, HCV or HIV result
 * of the patient from the last 90 days, for the infection concerned. A sero-negative patient found positive is isolated
 * at once; taking a patient off a positive status waits for a second person, never the one who asked. A sero-negative
 * patient's re-screening is recorded here too, on the three screens, at once: the status does not change.
 */
export function InfectionStatusDialog({ profile, onClose }: { profile: DialysisProfileDto; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [status, setStatus] = useState<SeroStatus | null>(null);
  const [resultId, setResultId] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const results = useQuery(dialysisQueries.infectionResults(profile.patientId));
  const tested = status ? infectionTested(profile.seroStatus, status) : null;
  const matching = (results.data ?? []).filter((r) => tested === null || r.infection === tested);
  const waits = status !== null && infectionStatusWaits(profile.seroStatus, status);
  const rescreening = isRescreening(profile.seroStatus, status);
  const change = useMutation({
    mutationFn: () =>
      dialysisApi.changeInfectionStatus(profile.patientId, {
        seroStatus: status!,
        labResultId: resultId!,
        reason: reason.trim(),
        version: profile.version,
      }),
    onSuccess: (asked) => {
      if (asked) {
        notify.success(
          'Change asked for',
          `${asked.summary}. It waits for a second person; the patient stays as they are until then.`,
        );
      } else if (rescreening) {
        notify.success(
          'Re-screening recorded',
          'The patient stays sero-negative; the next re-screening falls due 90 days after the oldest of the three results.',
        );
      } else {
        notify.success(
          'Infection status changed',
          `The patient is now ${seroLabel[status!].toLowerCase()}: only machines of that category can be assigned.`,
        );
      }

      void queryClient.invalidateQueries({ queryKey: dialysisKeys.all });
      onClose();
    },
  });
  const ready = status !== null && resultId !== null && reason.trim().length >= 5;

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !change.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 600 }}>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (ready) {
              change.mutate();
            }
          }}
          noValidate
        >
          <DialogBody>
            <DialogTitle>Change infection status</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <Field label={`Now ${seroLabel[profile.seroStatus].toLowerCase()}. Change to`} required>
                <RadioGroup
                  value={status ?? ''}
                  onChange={(_, d) => {
                    setStatus(d.value as SeroStatus);
                    setResultId(null);
                  }}
                >
                  {SERO_STATUSES.filter(
                    (s) =>
                      s !== 'AwaitingSerology' && (s !== profile.seroStatus || isRescreening(profile.seroStatus, s)),
                  ).map((s) => (
                    <Radio
                      key={s}
                      value={s}
                      label={
                        isRescreening(profile.seroStatus, s)
                          ? `${seroLabel[s]} again (record a re-screening)`
                          : seroLabel[s]
                      }
                    />
                  ))}
                </RadioGroup>
              </Field>
              {status && (
                <Field
                  label={
                    tested === null
                      ? 'One of the three screening results it rests on (HBsAg, hepatitis C, HIV: the latest of each must be non-reactive)'
                      : `The ${tested === 'HBsAg' ? 'HBsAg' : tested === 'HCV' ? 'hepatitis C' : 'HIV'} result it rests on`
                  }
                  required
                  validationMessage={
                    results.isSuccess && matching.length === 0
                      ? 'No verified result for this infection from the last 90 days. Order the test first.'
                      : undefined
                  }
                >
                  {results.isLoading ? (
                    <Spinner size="tiny" label="Loading the patient's results…" />
                  ) : (
                    <RadioGroup value={resultId ?? ''} onChange={(_, d) => setResultId(d.value)}>
                      {matching.map((r) => (
                        <Radio
                          key={r.id}
                          value={r.id}
                          label={`${r.testName}: ${r.value ?? '—'}${r.flag ? ` (${r.flag})` : ''}, ${r.sampleCollected ? 'sample taken' : 'verified'} ${formatDateOnly(r.testedOn)}`}
                        />
                      ))}
                    </RadioGroup>
                  )}
                </Field>
              )}
              <Field label="Reason" required hint="At least 5 characters.">
                <Textarea value={reason} maxLength={500} onChange={(_, d) => setReason(d.value)} />
              </Field>
              {status && (
                <MessageBar intent={waits ? 'warning' : 'info'} layout="multiline">
                  <MessageBarBody>
                    <MessageBarTitle>{waits ? 'Waits for a second person' : 'Made at once'}</MessageBarTitle>
                    {waits
                      ? `Taking the patient off ${seroLabel[profile.seroStatus].toLowerCase()} machines waits for someone who approves infection status changes (not you). The patient stays ${seroLabel[profile.seroStatus].toLowerCase()} until then.`
                      : rescreening
                        ? 'The patient stays sero-negative, on the machines they use. The re-screening is no longer due: the next falls due 90 days after the oldest of the three results.'
                        : profile.seroStatus === 'AwaitingSerology'
                          ? `The result puts the patient on record as ${seroLabel[status].toLowerCase()}: from now on only machines of that category can be assigned. Reassign sessions already booked on the awaiting-serology machine.`
                          : `The patient is isolated now: only ${seroLabel[status].toLowerCase()} machines can be assigned. Reassign sessions already booked.`}
                  </MessageBarBody>
                </MessageBar>
              )}
              <ActionError error={change.error} />
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={change.isPending}>
                Cancel
              </Button>
              <Button type="submit" appearance="primary" disabled={!ready || change.isPending}>
                {waits ? 'Ask for the change' : rescreening ? 'Record re-screening' : 'Change status'}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}
