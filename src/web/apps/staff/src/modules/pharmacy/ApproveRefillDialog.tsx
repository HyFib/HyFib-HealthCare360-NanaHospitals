import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
} from '@fluentui/react-components';
import { isApiError } from '@hc360/core';
import { useUnsavedChanges } from '@hc360/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { dispensingSafetyQueries, pharmacyApi, type RefillRequestDto } from './api';
import {
  DISPENSING_SAFETY_BLOCK,
  dispensingAlertsFromProblem,
  overrideReasonProblem,
  reasonToSend,
  type DispensingAlert,
} from './dispensingSafety';
import { DispensingSafetyReview } from './DispensingSafetyReview';
import { isRegistrationLapsed, OVERRIDE_REASON_MAXIMUM, OVERRIDE_REASON_MINIMUM } from './refillOverride';

/**
 * Approving a refill uses one of the prescription's authorised refills and queues it again, in the name of the doctor who
 * wrote the prescription. It is checked for allergies and interactions as an e-prescription is checked at signing (an allergy
 * recorded since, a medicine started since, what the pharmacy dispensed to the patient lately): what the check finds is shown
 * here before the approval. Warnings need no reason; what stops it is queued anyway only with the pharmacist's clinical
 * reason. When the server refuses because the prescriber's medical council registration has lapsed (it says so), the reason
 * dialog opens: a clinical reason of at least 10 characters approves it anyway, and the refill reaches the dispensing
 * pharmacist marked, to acknowledge before dispensing it. The server keeps both reasons in the audit trail at Critical.
 */
export function ApproveRefillDialog({
  request,
  onApproved,
  onClose,
}: {
  request: RefillRequestDto;
  onApproved: (queueEntryId: string, found: readonly DispensingAlert[]) => void;
  onClose: () => void;
}) {
  const check = useQuery(dispensingSafetyQueries.refill(request.id));
  const [refused, setRefused] = useState<DispensingAlert[] | null>(null);
  const [reason, setReason] = useState('');
  const [lapse, setLapse] = useState<string | null>(null);
  const alerts = refused ?? check.data?.alerts ?? [];
  const stopped = alerts.some((a) => a.isBlocking);
  const approve = useMutation({
    // `overrideReason`: the clinical reason for refilling in the name of a doctor whose registration has lapsed, once asked.
    mutationFn: (overrideReason?: string) =>
      pharmacyApi.approveRefill(request.id, { overrideReason, safetyOverrideReason: reasonToSend(stopped, reason) }),
    onSuccess: (result) => onApproved(result.queueEntryId, result.safetyAlerts ?? []),
    onError: (error, overrideReason) => {
      if (overrideReason !== undefined) {
        return; // Shown inside the reason dialog.
      }

      if (isRegistrationLapsed(error)) {
        setLapse(error.userMessage);
        return;
      }

      const found = isApiError(error) ? dispensingAlertsFromProblem(error.code, error.data) : null;
      if (found) {
        setRefused(found);
      }
    },
  });
  const what = 'queuing the refill anyway';
  const blocked = (stopped && overrideReasonProblem(reason, what) !== null) || check.isLoading;
  const guard = useUnsavedChanges({ dirty: reason !== '', busy: approve.isPending, onClose });
  const refusal =
    approve.error &&
    !isRegistrationLapsed(approve.error) &&
    !(isApiError(approve.error) && approve.error.code === DISPENSING_SAFETY_BLOCK)
      ? approve.error
      : null;

  if (lapse !== null) {
    return (
      <ReasonDialog
        title="The prescriber's registration has lapsed"
        label="Clinical reason for going ahead"
        confirmLabel="Approve the refill anyway"
        minLength={OVERRIDE_REASON_MINIMUM}
        maxLength={OVERRIDE_REASON_MAXIMUM}
        busy={approve.isPending}
        error={isRegistrationLapsed(approve.error) ? undefined : approve.error}
        placeholder="e.g. Chronic hypertension, stopping now would leave a gap in therapy"
        onSubmit={(given) => approve.mutate(given)}
        onClose={onClose}
      >
        {lapse}
      </ReasonDialog>
    );
  }

  return (
    <>
      <Dialog open modalType="alert" onOpenChange={guard.onOpenChange}>
        <DialogSurface style={{ maxWidth: 600 }}>
          <DialogBody>
            <DialogTitle>{`Approve the refill for ${request.patientName}?`}</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <Text>
                One of the authorised refills of prescription {request.prescriptionNumber} is used, and the full
                prescription goes into the dispensing queue. The patient is told it is being prepared. It is checked for
                allergies and interactions first.
              </Text>
              <DispensingSafetyReview
                alerts={alerts}
                reason={reason}
                onReasonChange={setReason}
                what={what}
                disabled={approve.isPending}
              />
              {check.isError && (
                <Caption1>
                  The allergy and interaction check could not be run now. It runs again when you approve.
                </Caption1>
              )}
              {refusal && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody>
                    {isApiError(refusal) ? refusal.userMessage : 'The refill could not be approved. Try again.'}
                  </MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={guard.requestClose} disabled={approve.isPending}>
                Go back
              </Button>
              <Button
                appearance="primary"
                disabled={blocked}
                disabledFocusable={approve.isPending}
                icon={approve.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
                onClick={() => !approve.isPending && !blocked && approve.mutate(undefined)}
              >
                {stopped ? 'Approve anyway' : 'Approve and queue'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
      {guard.dialogs}
    </>
  );
}
