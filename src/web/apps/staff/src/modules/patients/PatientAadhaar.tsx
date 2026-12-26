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
  makeStyles,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { EyeRegular } from '@fluentui/react-icons';
import { isApiError } from '@hc360/core';
import { useNotify, useUnsavedChanges } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { patientKeys } from './api';
import {
  AADHAAR_CONSENT_LABEL,
  AADHAAR_INVALID,
  AADHAAR_OPEN,
  AADHAAR_RECORD,
  aadhaarApi,
  maskedAadhaar,
  patientAadhaarQuery,
  type PatientAadhaar,
} from './aadhaar';
import { isValidAadhaar } from './validation';

const useStyles = makeStyles({
  row: { display: 'inline-flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' },
  form: { display: 'flex', flexDirection: 'column', gap: '12px' },
  muted: { color: tokens.colorNeutralForeground3 },
  number: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase600, letterSpacing: '1px' },
});

/** What a refusal says: the server's own words, or that it could not be reached. */
const refusal = (error: unknown): string =>
  isApiError(error) ? error.userMessage : 'The server could not be reached. Try again.';

/**
 * The patient's Aadhaar number at a desk that is not registration (OP check-in, admission, the lab counter): its last four
 * digits when one is on record, so nobody asks for it twice, and "Add Aadhaar" when none is, for those who may add one. It is
 * kept on the patient's record, where every desk finds it. Optional everywhere: nothing on the screen waits for it.
 */
export function PatientAadhaarLine({ patientId }: { patientId: string }) {
  const styles = useStyles();
  const aadhaar = useQuery(patientAadhaarQuery(patientId));
  // Not shown while it loads or when it cannot be read (a restricted record): the desk's own work goes on without it.
  if (!aadhaar.data) {
    return null;
  }
  return (
    <div className={styles.row}>
      <Caption1 className={styles.muted}>Aadhaar</Caption1>
      <AadhaarStatus patientId={patientId} aadhaar={aadhaar.data} />
    </div>
  );
}

/** The number masked, or that none is on record, with "Add Aadhaar" where one can be added. */
export function AadhaarStatus({ patientId, aadhaar }: { patientId: string; aadhaar: PatientAadhaar }) {
  const styles = useStyles();
  const canRecord = usePermission(AADHAAR_RECORD);
  const [adding, setAdding] = useState(false);
  return (
    <span className={styles.row}>
      <Text>{aadhaar.last4 ? maskedAadhaar(aadhaar.last4) : 'Not on record'}</Text>
      {canRecord && !aadhaar.inFull && (
        <Button size="small" appearance="transparent" onClick={() => setAdding(true)}>
          {aadhaar.last4 ? 'Add the full number' : 'Add Aadhaar'}
        </Button>
      )}
      {adding && <AddAadhaarDialog patientId={patientId} last4={aadhaar.last4} onClose={() => setAdding(false)} />}
    </span>
  );
}

/**
 * Takes a patient's Aadhaar number and their agreement. No form element: the dialog opens over other forms (check-in), whose
 * submit it must not set off.
 */
export function AddAadhaarDialog({
  patientId,
  last4,
  onClose,
}: {
  patientId: string;
  /** The last four digits on record, when they are all there is of the number. */
  last4: string | null;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [number, setNumber] = useState('');
  const [consent, setConsent] = useState(false);
  const invalid = number.trim() !== '' && !isValidAadhaar(number);
  const ready = number.trim() !== '' && !invalid && consent;

  const record = useMutation({
    mutationFn: () => aadhaarApi.record(patientId, number.trim(), consent),
    onSuccess: (saved) => {
      queryClient.setQueryData(patientAadhaarQuery(patientId).queryKey, saved);
      void queryClient.invalidateQueries({ queryKey: patientKeys.detail(patientId) });
      notify.success('Aadhaar number added', saved.last4 ? maskedAadhaar(saved.last4) : undefined);
      onClose();
    },
  });
  const save = () => {
    if (ready && !record.isPending) {
      record.mutate();
    }
  };
  const guard = useUnsavedChanges({ dirty: number.trim() !== '' || consent, busy: record.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 480 }}>
        <DialogBody>
          <DialogTitle>{last4 ? `Add the full number ending ${last4}` : 'Add Aadhaar number'}</DialogTitle>
          <DialogContent>
            <div className={styles.form}>
              <Text>
                It is optional: a patient is served the same without it. HC360 keeps the number encrypted and shows
                staff its last four digits.
              </Text>
              <Field
                label="Aadhaar number"
                validationMessage={invalid ? AADHAAR_INVALID : undefined}
                validationState={invalid ? 'error' : 'none'}
              >
                <Input
                  value={number}
                  onChange={(_, data) => setNumber(data.value)}
                  onKeyDown={(event) => {
                    if (event.key === 'Enter') {
                      event.preventDefault();
                      save();
                    }
                  }}
                  maxLength={14}
                  inputMode="numeric"
                  autoComplete="off"
                  autoFocus
                />
              </Field>
              <Checkbox
                checked={consent}
                onChange={(_, data) => setConsent(data.checked === true)}
                label={AADHAAR_CONSENT_LABEL}
              />
              {record.error && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody>{refusal(record.error)}</MessageBarBody>
                </MessageBar>
              )}
            </div>
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={!ready || record.isPending}
              icon={record.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={save}
            >
              Add
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

const REASON_MIN = 10;

/**
 * "Show in full" for those who may open an Aadhaar number: it asks why, records it, and shows the number until the dialog is
 * closed. Nothing for anyone else.
 */
export function OpenAadhaarButton({ path, whose }: { path: string; whose: string }) {
  const canOpen = usePermission(AADHAAR_OPEN);
  const [open, setOpen] = useState(false);
  if (!canOpen) {
    return null;
  }
  return (
    <>
      <Button size="small" appearance="transparent" icon={<EyeRegular />} onClick={() => setOpen(true)}>
        Show in full
      </Button>
      {open && <OpenAadhaarDialog path={path} whose={whose} onClose={() => setOpen(false)} />}
    </>
  );
}

function OpenAadhaarDialog({ path, whose, onClose }: { path: string; whose: string; onClose: () => void }) {
  const styles = useStyles();
  const [reason, setReason] = useState('');
  // Kept by this dialog alone, never in the query cache: it goes when the dialog closes.
  const open = useMutation({ mutationFn: () => aadhaarApi.open(path, reason.trim()), gcTime: 0 });
  const ready = reason.trim().length >= REASON_MIN;

  return (
    <Dialog open onOpenChange={(_, data) => !data.open && onClose()}>
      <DialogSurface style={{ maxWidth: 480 }}>
        <DialogBody>
          <DialogTitle>Aadhaar number of {whose}</DialogTitle>
          <DialogContent>
            {open.data ? (
              <div className={styles.form} role="status">
                <span className={styles.number}>{open.data.number}</span>
                <Caption1 className={styles.muted}>Your name, the time and your reason are recorded.</Caption1>
              </div>
            ) : (
              <div className={styles.form}>
                <Field
                  label="Why you need the full number"
                  required
                  hint="At least 10 characters. It is recorded with your name."
                >
                  <Textarea
                    value={reason}
                    maxLength={300}
                    rows={2}
                    autoFocus
                    onChange={(_, data) => setReason(data.value)}
                  />
                </Field>
                {open.error && (
                  <MessageBar intent="error" layout="multiline">
                    <MessageBarBody>{refusal(open.error)}</MessageBarBody>
                  </MessageBar>
                )}
              </div>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>{open.data ? 'Close' : 'Cancel'}</Button>
            {!open.data && (
              <Button
                appearance="primary"
                disabled={!ready || open.isPending}
                icon={open.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
                onClick={() => open.mutate()}
              >
                Show the number
              </Button>
            )}
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
