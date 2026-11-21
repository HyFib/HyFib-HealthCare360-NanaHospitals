import { ConfirmDialog, useNotify } from '@hc360/ui';
import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { pharmacyApi, type RefillRequestDto } from './api';
import { isRegistrationLapsed, OVERRIDE_REASON_MAXIMUM, OVERRIDE_REASON_MINIMUM } from './refillOverride';

/**
 * Approves a refill request. When the server refuses because the prescriber's medical council registration has lapsed (it
 * says so), the reason dialog opens: a clinical reason of at least 10 characters approves it anyway, audited at Critical, and
 * the refill reaches the dispensing pharmacist marked, to acknowledge before dispensing it.
 */
export function ApproveRefillDialog({
  request,
  onApproved,
  onClose,
}: {
  request: RefillRequestDto;
  onApproved: (queueEntryId: string) => void;
  onClose: () => void;
}) {
  const notify = useNotify();
  const [lapse, setLapse] = useState<string | null>(null);
  const approve = useMutation({
    mutationFn: (overrideReason?: string) => pharmacyApi.approveRefill(request.id, overrideReason),
    onSuccess: (result) => onApproved(result.queueEntryId),
    onError: (error, overrideReason) => {
      if (overrideReason !== undefined) {
        return; // Shown inside the reason dialog.
      }

      if (isRegistrationLapsed(error)) {
        setLapse(error.userMessage);
      } else {
        onClose();
        notify.error(error, 'Could not approve the refill');
      }
    },
  });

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
        onSubmit={(reason) => approve.mutate(reason)}
        onClose={onClose}
      >
        {lapse}
      </ReasonDialog>
    );
  }

  return (
    <ConfirmDialog
      open
      title={`Approve the refill for ${request.patientName}?`}
      confirmLabel="Approve and queue"
      busy={approve.isPending}
      onConfirm={() => approve.mutate(undefined)}
      onCancel={onClose}
    >
      One of the authorised refills of prescription {request.prescriptionNumber} is used, and the full prescription goes
      into the dispensing queue. The patient is told it is being prepared.
    </ConfirmDialog>
  );
}
