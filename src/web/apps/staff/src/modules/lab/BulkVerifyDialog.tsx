import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Switch,
  Text,
  tokens,
} from '@fluentui/react-components';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueries, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { errorData, errorMessage, hasErrorCode } from './common/errors';
import {
  labApi,
  labKeys,
  labQueries,
  type QcLockout,
  type RefusedVerificationResult,
  type ResultSheet,
  type VerifiedResult,
  type VerifyResultsRequest,
} from './api';
import { QcOverrideDialog } from './QcOverrideDialog';
import { planBulkVerification } from './worklist';

const useStyles = makeStyles({
  content: { display: 'flex', flexDirection: 'column', gap: '12px' },
  list: { margin: 0, paddingLeft: '18px', display: 'flex', flexDirection: 'column', gap: '4px' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * Pathologist bulk verification across tubes: only normal results are verified together; anything flagged, critical,
 * delta-failed or with remarks stays on the worklist for an individual look. QC lockouts still apply. The request is a
 * bulk verification (`bulk`), so the server verifies normal results only, whatever this screen planned, and each result
 * at the version of the plan this dialog showed: a result that changes after it was shown (the worklist refreshes live)
 * is left out and named. When the server finds one not normal, or changed, nothing is verified: those are left out, and
 * the samples are read again.
 */
export function BulkVerifyDialog({
  sampleIds,
  onClose,
  onDone,
}: {
  sampleIds: readonly string[];
  onClose: () => void;
  onDone: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [release, setRelease] = useState(true);
  const [lockouts, setLockouts] = useState<{ items: QcLockout[]; request: VerifyResultsRequest } | null>(null);
  // The plan as this dialog first showed it: each normal result with the version it was planned at (L5).
  const [shown, setShown] = useState<ReadonlyMap<string, number> | null>(null);
  // Results the server would not verify (not normal, or changed since the samples were read): left out from then on.
  const [refused, setRefused] = useState<ReadonlySet<string>>(() => new Set());
  const sheets = useQueries({ queries: sampleIds.map((id) => labQueries.sheet(id)) });
  const failed = sheets.filter((sheet) => sheet.error).length;
  const current = sheets
    .map((sheet) => sheet.data)
    .filter((sheet): sheet is ResultSheet => Boolean(sheet))
    .map(planBulkVerification);
  // Planned from the samples as they are now: a copy kept from earlier is read again first.
  if (shown === null && !sheets.some((sheet) => sheet.isFetching)) {
    setShown(new Map(current.flatMap((plan) => plan.ready).map((result) => [result.resultId, result.version])));
  }
  const loading = shown === null;
  // The worklist refreshes the samples live: a result entered again after the plan was shown, or entered since, is not
  // verified on the strength of it. It is left out and named, to be looked at on its sample's own sheet.
  const planned = (result: VerifiedResult) =>
    shown?.get(result.resultId) === result.version && !refused.has(result.resultId);
  const changed = current.flatMap((plan) =>
    plan.sheet.lines
      .filter((line) =>
        shown?.has(line.resultId)
          ? shown.get(line.resultId) !== line.version
          : shown !== null && plan.ready.some((result) => result.resultId === line.resultId),
      )
      .map((line) => `${line.testName} on tube ${plan.sheet.barcode}`),
  );
  const plans = current.map((plan) => ({ ...plan, ready: plan.ready.filter(planned) }));
  const ready = plans.flatMap((plan) => plan.ready).slice(0, 200);
  const samples = plans.filter((plan) => plan.ready.length > 0).length;
  const held = plans.reduce((sum, plan) => sum + plan.held, 0);
  const tubeNotice = plans.reduce((sum, plan) => sum + plan.tubeNotice, 0);

  const verify = useMutation({
    mutationFn: (request: VerifyResultsRequest) => labApi.verifyResults(request),
    onSuccess: (outcome) => {
      notify.success(
        `${outcome.verified} normal results verified`,
        outcome.releasedItemIds.length ? `${outcome.releasedItemIds.length} tests released.` : undefined,
      );
      void queryClient.invalidateQueries({ queryKey: labKeys.sheets });
      void queryClient.invalidateQueries({ queryKey: labKeys.worklist });
      void queryClient.invalidateQueries({ queryKey: labKeys.orders });
      void queryClient.invalidateQueries({ queryKey: labKeys.reports });
      onDone();
    },
    onError: (error, request) => {
      if (hasErrorCode(error, 'lab.qc_lockout')) {
        setLockouts({ items: errorData<{ lockouts?: QcLockout[] }>(error)?.lockouts ?? [], request });
        return;
      }
      // A result changed since the samples were read, or the server found one not normal: nothing was verified. Those are
      // left out, and the samples are read again, so what is verified next is the rest, as it is now.
      if (hasErrorCode(error, 'lab.result_changed') || hasErrorCode(error, 'lab.bulk_not_normal')) {
        const named = errorData<{ results?: RefusedVerificationResult[] }>(error)?.results ?? [];
        setRefused((before) => new Set([...before, ...named.map((result) => result.id)]));
        void queryClient.invalidateQueries({ queryKey: labKeys.sheets });
      }
    },
  });

  if (lockouts) {
    return (
      <QcOverrideDialog
        assays={lockouts.items.map((item) => ({ testName: item.testName, violations: item.violations }))}
        busy={verify.isPending}
        onCancel={() => setLockouts(null)}
        onConfirm={(reason) => {
          const request = { ...lockouts.request, qcOverrideReason: reason };
          setLockouts(null);
          verify.mutate(request);
        }}
      />
    );
  }

  return (
    <Dialog open onOpenChange={(_, data) => !data.open && !verify.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 620 }}>
        <DialogBody>
          <DialogTitle>Verify normal results</DialogTitle>
          <DialogContent className={styles.content}>
            {loading ? (
              <Spinner label="Checking the selected samples…" />
            ) : (
              <>
                {failed > 0 && (
                  <MessageBar intent="warning">
                    <MessageBarBody>
                      {failed} of the selected samples could not be opened and are left out.
                    </MessageBarBody>
                  </MessageBar>
                )}
                {verify.error && !hasErrorCode(verify.error, 'lab.qc_lockout') && (
                  <MessageBar intent="error">
                    <MessageBarBody>{errorMessage(verify.error, 'The results could not be verified.')}</MessageBarBody>
                  </MessageBar>
                )}
                {changed.length > 0 && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>Changed after the samples were read</MessageBarTitle>
                      {changed.join(', ')}: left out of this verification. Open the sample to look at{' '}
                      {changed.length === 1 ? 'it as it is' : 'them as they are'} now.
                    </MessageBarBody>
                  </MessageBar>
                )}
                {ready.length === 0 ? (
                  <Text>
                    None of the selected samples has normal results waiting for verification. Open each sample to review
                    its results.
                  </Text>
                ) : (
                  <>
                    <Text>
                      {ready.length} normal {ready.length === 1 ? 'result' : 'results'} on {samples}{' '}
                      {samples === 1 ? 'sample' : 'samples'} will be verified.
                    </Text>
                    <ul className={styles.list}>
                      {plans
                        .filter((plan) => plan.ready.length > 0)
                        .map((plan) => (
                          <li key={plan.sheet.sampleId}>
                            <Text weight="semibold">{plan.sheet.patientName}</Text>{' '}
                            <Caption1 className={styles.muted}>
                              {plan.sheet.barcode} · {plan.ready.length} to verify
                              {plan.held ? ` · ${plan.held} left for review` : ''}
                            </Caption1>
                          </li>
                        ))}
                    </ul>
                  </>
                )}
                {held > 0 && (
                  <Caption1 className={styles.muted}>
                    {held} {held === 1 ? 'result is' : 'results are'} left for individual review (flagged, critical,
                    large change from the previous result, or with remarks).
                  </Caption1>
                )}
                {tubeNotice > 0 && (
                  <MessageBar intent="warning">
                    <MessageBarBody>
                      {tubeNotice} {tubeNotice === 1 ? 'result is' : 'results are'} for a tube whose number may have
                      been mistyped (made before tube numbers had a check digit, or a number one digit away from one).
                      Open each sample, check the patient&apos;s name on the analyser against the tube&apos;s label, and
                      verify it there.
                    </MessageBarBody>
                  </MessageBar>
                )}
                <Switch
                  checked={release}
                  onChange={(_, data) => setRelease(data.checked)}
                  label="Release tests that become complete"
                />
              </>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={verify.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={loading || ready.length === 0 || verify.isPending}
              icon={verify.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() =>
                verify.mutate({ results: ready, qcOverrideReason: null, criticalCall: null, release, bulk: true })
              }
            >
              Verify {ready.length} {ready.length === 1 ? 'result' : 'results'}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
