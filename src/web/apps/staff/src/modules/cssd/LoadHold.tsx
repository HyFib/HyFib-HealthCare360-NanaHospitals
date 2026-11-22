import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ReasonDialog } from '@/modules/inpatient/ReasonDialog';
import { cssdApi, cssdKeys, type LoadDto, type ReleaseHold } from './api';

const HOLD_TITLE: Record<string, string> = {
  'cssd.implant_quarantine': 'Held: implant load waiting for its biological indicator',
  'cssd.bi_overdue': 'Held: no current biological indicator test on this sterilizer',
  'cssd.load_in_lookback': 'Never to be released: a later biological indicator of this sterilizer failed',
};

/** What going out early means for this hold, in plain words, for the person asked for the reason. */
function earlyReleaseWords(hold: ReleaseHold): string {
  const what =
    hold.code === 'cssd.implant_quarantine'
      ? 'This implant load goes out before its biological indicator result, on its Class 5 integrator, which passed.'
      : 'This load goes out although its sterilizer had no current biological indicator test cycle.';
  return `${what} The load and its packs are marked as released early, and the reason is recorded for review. If a biological indicator then fails, the recall names the patients its packs were used on.`;
}

/**
 * Why a completed load is held (an implant load waiting for its own biological indicator, a sterilizer's BI test overdue, or
 * the look-back of a failed BI), and the emergency path where there is one: release early on a clinical reason of at least
 * 10 characters, which the server records as a critical audit entry.
 */
export function LoadHoldBanner({ load, canRelease }: { load: LoadDto; canRelease: boolean }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const release = useMutation({
    mutationFn: (reason: string) => cssdApi.releaseLoadEarly(load.id, reason),
    onSuccess: (released) => {
      notify.warning(
        `Load ${released.cycleNumber} released early`,
        'Record the patient each pack is used on: if a biological indicator fails, the recall names them.',
      );
      setAsking(false);
      void queryClient.invalidateQueries({ queryKey: cssdKeys.all });
    },
  });

  const hold = load.status === 'Completed' ? load.hold : null;
  if (!hold) {
    return null;
  }

  return (
    <>
      <MessageBar intent={hold.code === 'cssd.load_in_lookback' ? 'error' : 'warning'} layout="multiline">
        <MessageBarBody>
          <MessageBarTitle>{HOLD_TITLE[hold.code] ?? 'Held'}</MessageBarTitle>
          {hold.message}
          {hold.earlyReleaseNeedsIntegrator && !hold.canReleaseEarly
            ? ' It goes out early only on a Class 5 integrator recorded as passed with the cycle.'
            : ''}
        </MessageBarBody>
        {canRelease && hold.canReleaseEarly && (
          <MessageBarActions>
            <Button onClick={() => setAsking(true)}>Release early</Button>
          </MessageBarActions>
        )}
      </MessageBar>
      <ReasonDialog
        open={asking}
        title={`Release load ${load.cycleNumber} early?`}
        description={earlyReleaseWords(hold)}
        label="Clinical reason"
        placeholder="e.g. Fracture neck of femur on the table; no other implant set in the hospital"
        hint="At least 10 characters"
        minLength={10}
        maxLength={1000}
        confirmLabel="Release early"
        destructive
        busy={release.isPending}
        error={release.error}
        onConfirm={(reason) => release.mutate(reason)}
        onCancel={() => {
          setAsking(false);
          release.reset();
        }}
      />
    </>
  );
}
