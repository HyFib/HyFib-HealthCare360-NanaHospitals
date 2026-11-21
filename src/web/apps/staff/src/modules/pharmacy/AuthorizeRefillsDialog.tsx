import {
  Button,
  Caption1,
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
} from '@fluentui/react-components';
import { formatDateOnly, isApiError, todayIso } from '@hc360/core';
import { useNotify, useUnsavedChanges, useValuesChanged } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { addDays, parseNumber } from '@/modules/inventory/format';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { pharmacyApi, type QueueEntryDetail } from './api';
import { isRegistrationLapsed, OVERRIDE_REASON_MAXIMUM, OVERRIDE_REASON_MINIMUM } from './refillOverride';

/**
 * Records the prescriber's refill authorisation. When the server refuses because the prescriber's medical council registration
 * has lapsed (it says so), the reason dialog opens: a clinical reason of at least 10 characters sends it again, audited.
 */
export function AuthorizeRefillsDialog({ entry, onClose }: { entry: QueueEntryDetail; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const today = todayIso();
  const minimum = Math.max(entry.refillsUsed, 1);
  const [refills, setRefills] = useState(String(Math.max(entry.refillsAuthorized, minimum)));
  const [validUntil, setValidUntil] = useState(
    entry.refillValidUntil && entry.refillValidUntil > today ? entry.refillValidUntil : addDays(today, 90),
  );
  const [note, setNote] = useState('');
  const count = parseNumber(refills) ?? 0;
  const valid =
    Number.isInteger(count) && count >= minimum && count <= 12 && validUntil > today && note.trim().length >= 3;
  // The server's refusal over a lapsed registration: asks for the clinical reason for going ahead.
  const [lapse, setLapse] = useState<string | null>(null);
  const save = useMutation({
    mutationFn: (overrideReason?: string) =>
      pharmacyApi.authorizeRefills(entry.id, { refills: count, validUntil, note: note.trim(), overrideReason }),
    onError: (error, overrideReason) => {
      if (overrideReason === undefined && isRegistrationLapsed(error)) {
        setLapse(error.userMessage);
      }
    },
    onSuccess: () => {
      notify.success(
        `${count} refill${count === 1 ? '' : 's'} authorised until ${formatDateOnly(validUntil)}`,
        'The patient can now ask for a refill at the counter or on the portal.',
      );
      void queryClient.invalidateQueries({ queryKey: ['pharmacy', 'queue', 'detail', entry.id] });
      onClose();
    },
  });
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ refills, validUntil, note }),
    busy: save.isPending,
    onClose,
  });

  return (
    <>
      <Dialog open onOpenChange={guard.onOpenChange}>
        <DialogSurface style={{ maxWidth: 480 }}>
          <DialogBody>
            <DialogTitle>Authorise refills</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <Caption1>
                For chronic medication only. Prescriptions with Schedule H1/X or narcotic medicines always need a new
                prescription.
              </Caption1>
              <Field label="Number of refills" required hint={`Between ${minimum} and 12`}>
                <Input
                  type="number"
                  min={minimum}
                  max={12}
                  value={refills}
                  onChange={(_, d) => setRefills(d.value)}
                  autoFocus
                />
              </Field>
              <Field label="Valid until" required>
                <Input
                  type="date"
                  min={addDays(today, 1)}
                  value={validUntil}
                  onChange={(_, d) => setValidUntil(d.value)}
                />
              </Field>
              <Field label="Authorised by" required hint='Record who authorised it, e.g. "Dr. Mehta, by phone, 25 Sep"'>
                <Input value={note} maxLength={300} onChange={(_, d) => setNote(d.value)} />
              </Field>
              {save.error && lapse === null && (
                <MessageBar intent="error">
                  <MessageBarBody>{isApiError(save.error) ? save.error.userMessage : 'Not saved.'}</MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={guard.requestClose} disabled={save.isPending}>
                Cancel
              </Button>
              <Button
                appearance="primary"
                disabled={!valid || save.isPending}
                // Keeps focus while saving: a disabled button drops it.
                disabledFocusable={save.isPending}
                onClick={() => save.mutate(undefined)}
              >
                Authorise
              </Button>
            </DialogActions>
          </DialogBody>
          {guard.dialogs}
        </DialogSurface>
      </Dialog>
      {lapse !== null && (
        <ReasonDialog
          title="The prescriber's registration has lapsed"
          label="Clinical reason for going ahead"
          confirmLabel="Record the refills anyway"
          minLength={OVERRIDE_REASON_MINIMUM}
          maxLength={OVERRIDE_REASON_MAXIMUM}
          busy={save.isPending}
          error={isRegistrationLapsed(save.error) ? undefined : save.error}
          placeholder="e.g. Chronic hypertension, stopping now would leave a gap in therapy"
          onSubmit={(reason) => save.mutate(reason)}
          onClose={() => setLapse(null)}
        >
          {lapse}
        </ReasonDialog>
      )}
    </>
  );
}
