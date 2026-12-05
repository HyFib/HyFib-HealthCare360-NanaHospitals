import { Field, Radio, RadioGroup } from '@fluentui/react-components';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { outpatientStepKeys } from '@/modules/front-office/outpatientSteps';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import {
  isVisitPrescription,
  PHARMACY_REMAINDERS,
  pharmacyApi,
  pharmacyKeys,
  REMAINDER_LABEL,
  type PharmacyRemainder,
  type QueueEntryDetail,
} from './api';

/**
 * Closes a prescription in the queue: what is still outstanding will not be dispensed. An out-patient prescription of a
 * visit also says why (declined, bought outside, not in stock), as its visit's pharmacy step needs; the server's refusal,
 * if any, is shown in the dialog.
 */
export function CloseEntryDialog({ entry, onClose }: { entry: QueueEntryDetail; onClose: () => void }) {
  const notify = useNotify();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const ofVisit = isVisitPrescription(entry);
  const [remainder, setRemainder] = useState<PharmacyRemainder | null>(null);
  const [asked, setAsked] = useState(false);
  const close = useMutation({
    mutationFn: (reason: string) => pharmacyApi.closeEntry(entry.id, reason, ofVisit ? remainder : null),
    onSuccess: () => {
      notify.success(`Prescription ${entry.prescriptionNumber} closed`);
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.queue });
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.dashboard });
      if (entry.visitId) {
        void queryClient.invalidateQueries({ queryKey: outpatientStepKeys.visit(entry.visitId) });
      }
      void navigate({ to: '/pharmacy/queue', search: { ip: entry.isInpatient || undefined } });
    },
  });
  const partial = entry.lines.some((l) => l.dispensedQuantity > 0);
  return (
    <ReasonDialog
      title={`Close prescription ${entry.prescriptionNumber}?`}
      confirmLabel="Close prescription"
      destructive
      busy={close.isPending}
      error={close.error}
      placeholder="e.g. Patient bought the rest outside, doctor stopped the medicine"
      extra={
        ofVisit && (
          <Field
            label="Why the rest was not dispensed"
            required
            hint="The visit's pharmacy step is done once its prescriptions are dispensed or closed saying why."
            validationMessage={asked && !remainder ? 'Choose why the rest was not dispensed.' : undefined}
          >
            <RadioGroup value={remainder ?? ''} onChange={(_, d) => setRemainder(d.value as PharmacyRemainder)}>
              {PHARMACY_REMAINDERS.map((r) => (
                <Radio key={r} value={r} label={REMAINDER_LABEL[r]} />
              ))}
            </RadioGroup>
          </Field>
        )
      }
      onSubmit={(reason) => {
        if (ofVisit && !remainder) {
          setAsked(true);
          return;
        }
        close.mutate(reason);
      }}
      onClose={onClose}
    >
      {partial
        ? 'Lines already partly supplied count as supplied; lines not started are cancelled. The prescription leaves the queue.'
        : 'Nothing has been supplied yet: every line is cancelled and the prescription leaves the queue.'}
    </ReasonDialog>
  );
}
