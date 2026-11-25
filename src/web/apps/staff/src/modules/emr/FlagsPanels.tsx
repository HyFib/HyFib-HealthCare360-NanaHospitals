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
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Switch,
  Text,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, AlertUrgentRegular, CheckmarkCircleRegular, ShieldErrorRegular } from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import { formatDate, formatDateOnly, isApiError, todayIso } from '@hc360/core';
import {
  applyServerErrors,
  ChoiceField,
  CloseRequestScope,
  ConfirmDialog,
  DataTable,
  DateField,
  FormGrid,
  SelectField,
  StatusBadge,
  TextAreaField,
  TextField,
  useCloseRequests,
  useNotify,
  useUnsavedChanges,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { z } from 'zod';
import { ignoreEscapeWhile } from '@/lib/dialogFocus';
import { usePermission } from '@/lib/permissions';
import { askedForApproval } from '@/modules/admin/api';
import { PendingGrantNotice } from '@/modules/admin/PendingGrantNotice';
import { approvalKeys } from '@/modules/approvals/api';
import {
  allergyChangeWaits,
  canRecordNoKnownAllergies,
  noKnownAllergiesRefusal,
  recordedByText,
} from './allergyStatus';
import {
  ALERT_TYPES,
  alertTypeLabel,
  ALLERGY_SEVERITIES,
  ALLERGY_TYPES,
  emrApi,
  emrKeys,
  emrQueries,
  type AllergyDto,
  type PatientAlertDto,
} from './api';
import { ReasonDialog } from './ui';

const useStyles = makeStyles({
  toolbar: { display: 'flex', gap: '12px', alignItems: 'center', flexWrap: 'wrap', marginBottom: '12px' },
  form: { display: 'flex', flexDirection: 'column', gap: '12px' },
  muted: { color: tokens.colorNeutralForeground3 },
  statement: { marginBottom: '12px' },
});

function severityTone(severity: string): 'danger' | 'warning' | 'informative' {
  return severity === 'Anaphylaxis' || severity === 'Severe' || severity === 'Critical'
    ? 'danger'
    : severity === 'Moderate' || severity === 'Warning'
      ? 'warning'
      : 'informative';
}

// ------------------------------------------------------------------------------------------------ allergies

const recordAllergySchema = z.object({
  allergen: z.string().trim().min(1, 'Enter the allergen.').max(200),
  type: z.enum(['Drug', 'Food', 'Environmental', 'Other']),
  severity: z.enum(['Mild', 'Moderate', 'Severe', 'Anaphylaxis']),
  reaction: z.string().max(300),
  onsetDate: z.string().nullable(),
  notes: z.string().max(500),
});

type RecordAllergyValues = z.infer<typeof recordAllergySchema>;

const updateAllergySchema = z
  .object({
    severity: z.enum(['Mild', 'Moderate', 'Severe', 'Anaphylaxis']),
    status: z.enum(['Active', 'Inactive', 'Resolved', 'EnteredInError']),
    reaction: z.string().max(300),
    statusReason: z.string().max(300),
    notes: z.string().max(500),
    changeReason: z.string().max(300),
  })
  .superRefine((values, ctx) => {
    if (values.status !== 'Active' && !values.statusReason.trim()) {
      ctx.addIssue({
        code: 'custom',
        path: ['statusReason'],
        message: 'Give a reason: this stops the allergy from appearing in prescribing checks.',
      });
    }
  });

type UpdateAllergyValues = z.infer<typeof updateAllergySchema>;

export function RecordAllergyDialog({
  patientId,
  open,
  onClose,
  onOpenExisting,
}: {
  patientId: string;
  open: boolean;
  onClose: () => void;
  onOpenExisting?: (allergyId: string) => void;
}) {
  const closing = useCloseRequests({ onClose });
  return (
    <Dialog open={open} onOpenChange={closing.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <CloseRequestScope value={closing}>
          {open && <RecordAllergyForm patientId={patientId} onClose={onClose} onOpenExisting={onOpenExisting} />}
        </CloseRequestScope>
      </DialogSurface>
    </Dialog>
  );
}

function RecordAllergyForm({
  patientId,
  onClose,
  onOpenExisting,
}: {
  patientId: string;
  onClose: () => void;
  onOpenExisting?: (allergyId: string) => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [duplicateId, setDuplicateId] = useState<string | null>(null);
  const form = useForm<RecordAllergyValues>({
    resolver: zodResolver(recordAllergySchema),
    defaultValues: { allergen: '', type: 'Drug', severity: 'Moderate', reaction: '', onsetDate: null, notes: '' },
  });

  const save = useMutation({
    mutationFn: (values: RecordAllergyValues) =>
      emrApi.recordAllergy(patientId, {
        allergen: values.allergen.trim(),
        type: values.type,
        severity: values.severity,
        reaction: values.reaction.trim() || null,
        onsetDate: values.onsetDate,
        notes: values.notes.trim() || null,
      }),
    onSuccess: (allergy) => {
      notify.success('Allergy recorded', `${allergy.allergen} now appears on the banner and in prescribing checks.`);
      void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
      onClose();
    },
    onError: (error) => {
      if (isApiError(error) && error.code === 'allergy.duplicate') {
        const data = error.data as { allergyId?: string } | undefined;
        setDuplicateId(data?.allergyId ?? null);
      } else if (!applyServerErrors(error, form.setError)) {
        notify.error(error, 'Could not record the allergy');
      }
    },
  });

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy: save.isPending, onClose });

  return (
    <form
      onSubmit={form.handleSubmit((values) => !save.isPending && save.mutate(values))}
      onKeyDown={ignoreEscapeWhile(save.isPending)}
      noValidate
    >
      <DialogBody>
        <DialogTitle>Record allergy</DialogTitle>
        <DialogContent className={styles.form}>
          {duplicateId !== null && (
            <MessageBar intent="warning">
              <MessageBarBody>This allergy is already recorded. Update the existing entry instead.</MessageBarBody>
              {onOpenExisting && duplicateId && (
                <MessageBarActions>
                  <Button onClick={() => onOpenExisting(duplicateId)}>Open it</Button>
                </MessageBarActions>
              )}
            </MessageBar>
          )}
          <TextField
            control={form.control}
            name="allergen"
            label="Allergen"
            required
            autoFocus
            maxLength={200}
            hint="Use the generic drug or class for medicines (e.g. Amoxicillin, Penicillins, Sulfa drugs, NSAIDs) so prescribing checks catch it."
          />
          <ChoiceField
            control={form.control}
            name="type"
            label="Type"
            options={ALLERGY_TYPES.map((t) => ({ value: t, label: t }))}
          />
          <ChoiceField
            control={form.control}
            name="severity"
            label="Severity"
            options={ALLERGY_SEVERITIES.map((s) => ({ value: s, label: s }))}
          />
          <FormGrid columns={2}>
            <TextField
              control={form.control}
              name="reaction"
              label="Reaction"
              placeholder="e.g. rash, breathlessness"
              maxLength={300}
            />
            <DateField control={form.control} name="onsetDate" label="Since" max={todayIso()} />
          </FormGrid>
          <TextAreaField control={form.control} name="notes" label="Notes" rows={2} maxLength={500} />
        </DialogContent>
        <DialogActions>
          <Button onClick={guard.requestClose} disabled={save.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            appearance="primary"
            disabled={save.isPending}
            // Keeps focus while saving (a disabled button drops it); Enter can still submit, which is ignored.
            disabledFocusable={save.isPending}
            icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
          >
            Record allergy
          </Button>
        </DialogActions>
      </DialogBody>
      {guard.dialogs}
    </form>
  );
}

function UpdateAllergyDialog({
  allergy,
  patientId,
  onClose,
}: {
  allergy: AllergyDto | null;
  patientId: string;
  onClose: () => void;
}) {
  const closing = useCloseRequests({ onClose });
  return (
    <Dialog open={allergy !== null} onOpenChange={closing.onOpenChange}>
      <DialogSurface style={{ maxWidth: 600 }}>
        <CloseRequestScope value={closing}>
          {allergy && <UpdateAllergyForm key={allergy.id} allergy={allergy} patientId={patientId} onClose={onClose} />}
        </CloseRequestScope>
      </DialogSurface>
    </Dialog>
  );
}

function UpdateAllergyForm({
  allergy,
  patientId,
  onClose,
}: {
  allergy: AllergyDto;
  patientId: string;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const voided = allergy.status === 'EnteredInError';
  const form = useForm<UpdateAllergyValues>({
    resolver: zodResolver(updateAllergySchema),
    defaultValues: {
      severity: allergy.severity,
      status: allergy.status,
      reaction: allergy.reaction ?? '',
      statusReason: allergy.statusReason ?? '',
      notes: allergy.notes ?? '',
      changeReason: '',
    },
  });
  const status = useWatch({ control: form.control, name: 'status' });
  const severity = useWatch({ control: form.control, name: 'severity' });
  // Taken out of the checks, or a lower severity: a prescriber who did not ask decides it (slice 7).
  const waits = !voided && !allergy.pendingChange && allergyChangeWaits(allergy, { status, severity });
  const lowers = waits && status === 'Active';

  const save = useMutation({
    mutationFn: (values: UpdateAllergyValues) =>
      emrApi.updateAllergy(allergy.id, {
        reaction: values.reaction.trim() || null,
        severity: values.severity,
        status: values.status,
        statusReason: values.statusReason.trim() || null,
        notes: values.notes.trim() || null,
        version: allergy.version,
        changeReason: values.changeReason.trim() || null,
      }),
    onSuccess: (saved) => {
      const asked = askedForApproval(saved);
      if (asked) {
        void queryClient.invalidateQueries({ queryKey: approvalKeys.all });
        notify.success(
          'Asked for approval',
          `${asked.summary}. A prescriber who did not ask decides it; until then the allergy stays in the prescribing checks as it is.`,
        );
      } else {
        notify.success('Allergy updated');
      }
      void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
      onClose();
    },
    onError: (error) => {
      if (isApiError(error) && error.isConflict) {
        notify.error(error, 'Someone else changed this allergy');
        void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
        onClose();
      } else if (!applyServerErrors(error, form.setError)) {
        notify.error(error, 'Could not update the allergy');
      }
    },
  });

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy: save.isPending, onClose });

  return (
    <form
      onSubmit={form.handleSubmit((values) => {
        if (lowers && !values.changeReason.trim()) {
          form.setError('changeReason', {
            message: 'Say why: a lower severity goes to a prescriber for approval, and they read your reason.',
          });
          return;
        }
        save.mutate(values);
      })}
      noValidate
    >
      <DialogBody>
        <DialogTitle>
          {allergy.allergen}
          <Caption1 block className={styles.muted}>
            {allergy.type} allergy · recorded {formatDate(allergy.recordedAt)}
          </Caption1>
        </DialogTitle>
        <DialogContent className={styles.form}>
          {voided ? (
            <MessageBar intent="info">
              <MessageBarBody>
                This entry was marked as entered in error and cannot be changed. Record a new allergy if needed.
              </MessageBarBody>
            </MessageBar>
          ) : (
            <>
              {allergy.pendingChange && (
                <PendingGrantNotice
                  approvalId={allergy.pendingChange.approvalId}
                  what={allergy.pendingChange.summary}
                  requestedBy={allergy.pendingChange.requestedBy}
                  requestedAt={allergy.pendingChange.requestedAt}
                  decides="A prescriber who did not ask decides it; until then the allergy stays in the prescribing checks as it is."
                />
              )}
              <ChoiceField
                control={form.control}
                name="severity"
                label="Severity"
                options={ALLERGY_SEVERITIES.map((s) => ({ value: s, label: s }))}
              />
              <TextField control={form.control} name="reaction" label="Reaction" maxLength={300} />
              <SelectField
                control={form.control}
                name="status"
                label="Status"
                options={[
                  { value: 'Active', label: 'Active' },
                  { value: 'Inactive', label: 'Inactive (no longer relevant)' },
                  { value: 'Resolved', label: 'Resolved (tolerates it now)' },
                  { value: 'EnteredInError', label: 'Entered in error' },
                ]}
              />
              {status !== 'Active' && (
                <>
                  <MessageBar intent="warning">
                    <MessageBarBody>
                      <MessageBarTitle>Asked for approval</MessageBarTitle>
                      An allergy that is not active is no longer checked when prescribing, so a prescriber who did not
                      ask approves it first; it stays active until then.
                    </MessageBarBody>
                  </MessageBar>
                  <TextField control={form.control} name="statusReason" label="Reason" required maxLength={300} />
                </>
              )}
              {lowers && (
                <>
                  <MessageBar intent="warning">
                    <MessageBarBody>
                      <MessageBarTitle>Asked for approval</MessageBarTitle>A lower severity softens the alert
                      prescribers see, so a prescriber who did not ask approves it first; the present severity stays
                      until then.
                    </MessageBarBody>
                  </MessageBar>
                  <TextField
                    control={form.control}
                    name="changeReason"
                    label="Why the severity is lower"
                    required
                    maxLength={300}
                  />
                </>
              )}
              <TextAreaField control={form.control} name="notes" label="Notes" rows={2} maxLength={500} />
            </>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={guard.requestClose} disabled={save.isPending}>
            {voided ? 'Close' : 'Cancel'}
          </Button>
          {!voided && (
            <Button
              type="submit"
              appearance="primary"
              disabled={save.isPending}
              icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
            >
              {waits ? 'Ask for approval' : 'Save'}
            </Button>
          )}
        </DialogActions>
      </DialogBody>
      {guard.dialogs}
    </form>
  );
}

export function AllergiesTab({ patientId }: { patientId: string }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canManage = usePermission('clinical.allergies.manage');
  const [showAll, setShowAll] = useState(false);
  const [recording, setRecording] = useState(false);
  const [confirmingNone, setConfirmingNone] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const allergies = useQuery(emrQueries.allergies(patientId, showAll));
  const status = useQuery(emrQueries.allergyStatus(patientId));
  const all = useQuery({ ...emrQueries.allergies(patientId, true), enabled: editingId !== null });
  const editing = editingId ? ((all.data ?? allergies.data)?.find((a) => a.id === editingId) ?? null) : null;
  const activeListed = (allergies.data ?? []).filter((a) => a.status === 'Active').length;

  const recordNone = useMutation({
    mutationFn: () => emrApi.recordNoKnownAllergies(patientId),
    onSuccess: (recorded) => {
      queryClient.setQueryData(emrKeys.allergyStatus(patientId), recorded);
      void queryClient.invalidateQueries({ queryKey: emrKeys.summary(patientId) });
      setConfirmingNone(false);
      notify.success('No known allergies recorded', 'The banner now shows it with your name and the time.');
    },
    onError: (error) => {
      if (noKnownAllergiesRefusal(error)) {
        // An allergy was recorded since this list loaded: show it and withdraw the action.
        void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
      }
    },
  });
  const closeNone = () => {
    setConfirmingNone(false);
    recordNone.reset();
  };

  return (
    <>
      <div className={styles.toolbar}>
        {canManage && (
          <Button appearance="primary" icon={<AddRegular />} onClick={() => setRecording(true)}>
            Record allergy
          </Button>
        )}
        {canRecordNoKnownAllergies(status.data?.status, canManage, activeListed) && (
          <Button icon={<CheckmarkCircleRegular />} onClick={() => setConfirmingNone(true)}>
            Record no known allergies
          </Button>
        )}
        <Switch checked={showAll} onChange={(_, d) => setShowAll(d.checked)} label="Show inactive and resolved" />
      </div>
      {status.data?.status === 'NoKnownAllergies' && (
        <MessageBar intent="success" className={styles.statement}>
          <MessageBarBody>
            <MessageBarTitle>No known allergies</MessageBarTitle>
            {recordedByText(status.data)} Recording an allergy replaces this statement.
          </MessageBarBody>
        </MessageBar>
      )}
      <DataTable
        ariaLabel="Allergies"
        rows={allergies.data}
        loading={allergies.isLoading}
        error={allergies.error}
        onRetry={() => void allergies.refetch()}
        getRowId={(a) => a.id}
        onRowClick={canManage ? (a) => setEditingId(a.id) : undefined}
        size="small"
        columns={[
          { key: 'allergen', header: 'Allergen', render: (a) => <Text weight="semibold">{a.allergen}</Text> },
          { key: 'type', header: 'Type', render: (a) => a.type },
          {
            key: 'severity',
            header: 'Severity',
            render: (a) => <StatusBadge status={a.severity} tone={severityTone(a.severity)} />,
          },
          { key: 'reaction', header: 'Reaction', render: (a) => a.reaction ?? '—' },
          {
            key: 'onset',
            header: 'Since',
            priority: 'low',
            render: (a) => (a.onsetDate ? formatDateOnly(a.onsetDate) : '—'),
          },
          {
            key: 'status',
            header: 'Status',
            render: (a) => (
              <span>
                <StatusBadge
                  status={a.status}
                  tone={a.status === 'Active' ? 'danger' : 'informative'}
                  label={a.status === 'EnteredInError' ? 'Entered in error' : undefined}
                />
                {a.pendingChange && (
                  <Caption1 block className={styles.muted}>
                    Change asked for approval: {a.pendingChange.summary}
                  </Caption1>
                )}
              </span>
            ),
          },
          { key: 'recorded', header: 'Recorded', priority: 'low', render: (a) => formatDate(a.recordedAt) },
        ]}
        emptyTitle={showAll ? 'No allergies recorded' : 'No active allergies'}
        emptyDescription={
          canManage
            ? 'Ask about drug, food and other allergies and record them here; drug allergies are checked on every prescription.'
            : undefined
        }
      />
      <RecordAllergyDialog
        patientId={patientId}
        open={recording}
        onClose={() => setRecording(false)}
        onOpenExisting={(id) => {
          setRecording(false);
          setEditingId(id);
        }}
      />
      <UpdateAllergyDialog allergy={editing} patientId={patientId} onClose={() => setEditingId(null)} />
      <ConfirmDialog
        open={confirmingNone}
        title="Record no known allergies?"
        confirmLabel="Record no known allergies"
        busy={recordNone.isPending}
        onConfirm={() => recordNone.mutate()}
        onCancel={closeNone}
      >
        <div className={styles.form}>
          <Text block>
            Record this only after asking the patient, or their family, about medicine, food and other allergies.
          </Text>
          <Text block>
            The banner will then show &quot;No known allergies&quot; with your name and the time. If an allergy is
            recorded later, it replaces this statement.
          </Text>
          {recordNone.error && (
            <MessageBar intent="error" layout="multiline" politeness="assertive">
              <MessageBarBody>
                <MessageBarTitle>Not recorded</MessageBarTitle>
                {noKnownAllergiesRefusal(recordNone.error) ??
                  (isApiError(recordNone.error) ? recordNone.error.userMessage : 'Please try again.')}
              </MessageBarBody>
            </MessageBar>
          )}
        </div>
      </ConfirmDialog>
    </>
  );
}

// ------------------------------------------------------------------------------------------------ alerts

/** Signs clinical notes: a doctor, who alone puts DNR on and asks for it to come off (slice 7). */
const SIGNS_NOTES = 'clinical.encounters.sign';

/** Six weeks: how long after a delivery she is scored on the maternity early warning chart (the server's rule too). */
const POSTNATAL_DAYS = 42;

const raiseAlertSchema = z
  .object({
    type: z.enum(['Dnr', 'FallRisk', 'Isolation', 'InfectionControl', 'Pregnancy', 'Custom']),
    title: z.string().max(200),
    detail: z.string().max(500),
    severity: z.enum(['Info', 'Warning', 'Critical']).nullable(),
    expiresOn: z.string().nullable(),
    deliveredOn: z.string().nullable(),
  })
  .superRefine((values, ctx) => {
    if (values.type === 'Pregnancy' && values.deliveredOn) {
      if (values.deliveredOn > todayIso() || values.deliveredOn < todayIso(-POSTNATAL_DAYS)) {
        ctx.addIssue({
          code: 'custom',
          path: ['deliveredOn'],
          message: 'Enter the day she delivered: today or within the last six weeks.',
        });
      }
    }
    if (values.type === 'Custom' && !values.title.trim()) {
      ctx.addIssue({ code: 'custom', path: ['title'], message: 'Give the alert a title.' });
    }
    if (values.type === 'Dnr' && values.expiresOn) {
      ctx.addIssue({
        code: 'custom',
        path: ['expiresOn'],
        message: "A DNR order has no end date: it stays until a doctor takes it off with a second doctor's agreement.",
      });
    }
    if (values.type === 'InfectionControl' && !values.detail.trim()) {
      ctx.addIssue({
        code: 'custom',
        path: ['detail'],
        message: 'Name the organism or infection (for example MRSA, open TB).',
      });
    }
  });

type RaiseAlertValues = z.infer<typeof raiseAlertSchema>;

const DETAIL_HINT: Record<RaiseAlertValues['type'], string> = {
  Dnr: 'Who decided and where the signed form is kept',
  FallRisk: 'Score or reason, e.g. Morse 55, on sedatives',
  Isolation: 'Precaution type: contact, droplet or airborne',
  InfectionControl: 'Organism or infection, e.g. MRSA, VRE, open TB',
  Pregnancy:
    'Gestation or LMP; set the expected delivery date as the end date. Her observations are scored on the maternity chart (MEWS)',
  Custom: 'What staff need to know',
};

export function RaiseAlertDialog({
  patientId,
  open,
  onClose,
}: {
  patientId: string;
  open: boolean;
  onClose: () => void;
}) {
  const closing = useCloseRequests({ onClose });
  return (
    <Dialog open={open} onOpenChange={closing.onOpenChange}>
      <DialogSurface style={{ maxWidth: 620 }}>
        <CloseRequestScope value={closing}>
          {open && <RaiseAlertForm patientId={patientId} onClose={onClose} />}
        </CloseRequestScope>
      </DialogSurface>
    </Dialog>
  );
}

function RaiseAlertForm({ patientId, onClose }: { patientId: string; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const form = useForm<RaiseAlertValues>({
    resolver: zodResolver(raiseAlertSchema),
    defaultValues: { type: 'FallRisk', title: '', detail: '', severity: null, expiresOn: null, deliveredOn: null },
  });
  const type = useWatch({ control: form.control, name: 'type' });
  // DNR records the treating doctor's decision: only someone who signs clinical notes puts it on (slice 7).
  const canDecideDnr = usePermission(SIGNS_NOTES);

  const save = useMutation({
    mutationFn: (values: RaiseAlertValues) =>
      emrApi.raiseAlert(patientId, {
        type: values.type,
        title: values.title.trim() || null,
        detail: values.detail.trim() || null,
        severity: values.severity,
        expiresOn: values.expiresOn,
        deliveredOn: values.type === 'Pregnancy' ? values.deliveredOn : null,
      }),
    onSuccess: (alert) => {
      notify.success('Alert added', `${alert.title} now shows on the patient banner.`);
      void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
      onClose();
    },
    onError: (error) => {
      if (!applyServerErrors(error, form.setError)) {
        notify.error(error, 'Could not add the alert');
      }
    },
  });

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy: save.isPending, onClose });

  return (
    <form
      onSubmit={form.handleSubmit((values) => !save.isPending && save.mutate(values))}
      onKeyDown={ignoreEscapeWhile(save.isPending)}
      noValidate
    >
      <DialogBody>
        <DialogTitle>Add patient alert</DialogTitle>
        <DialogContent className={styles.form}>
          <SelectField
            control={form.control}
            name="type"
            label="Alert"
            options={ALERT_TYPES.filter((t) => t !== 'Dnr' || canDecideDnr).map((t) => ({
              value: t,
              label: alertTypeLabel[t],
            }))}
          />
          {type === 'Custom' && (
            <TextField control={form.control} name="title" label="Title" required autoFocus maxLength={200} />
          )}
          <TextAreaField
            control={form.control}
            name="detail"
            label="Details"
            required={type === 'InfectionControl'}
            rows={2}
            maxLength={500}
            hint={DETAIL_HINT[type]}
          />
          <FormGrid columns={2}>
            <SelectField
              control={form.control}
              name="severity"
              label="Banner colour"
              placeholder="Default for this alert"
              options={[
                { value: 'Critical', label: 'Critical (red)' },
                { value: 'Warning', label: 'Warning (amber)' },
                { value: 'Info', label: 'Information' },
              ]}
            />
            {type !== 'Dnr' && (
              <DateField control={form.control} name="expiresOn" label="Until (optional)" min={todayIso()} />
            )}
          </FormGrid>
          {type === 'Pregnancy' && (
            <DateField
              control={form.control}
              name="deliveredOn"
              label="Delivered on (if she has delivered)"
              min={todayIso(-POSTNATAL_DAYS)}
              max={todayIso()}
              hint="For a delivery elsewhere, or not yet in the birth register: the postnatal maternity chart for six weeks after it"
            />
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={guard.requestClose} disabled={save.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            appearance="primary"
            icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : <AlertUrgentRegular />}
            disabled={save.isPending}
            // Keeps focus while saving (a disabled button drops it); Enter can still submit, which is ignored.
            disabledFocusable={save.isPending}
          >
            Add alert
          </Button>
        </DialogActions>
      </DialogBody>
      {guard.dialogs}
    </form>
  );
}

export function AlertsTab({ patientId }: { patientId: string }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canManage = usePermission('clinical.alerts.manage');
  const canDecideDnr = usePermission(SIGNS_NOTES);
  const [showAll, setShowAll] = useState(false);
  const [raising, setRaising] = useState(false);
  const [deactivating, setDeactivating] = useState<PatientAlertDto | null>(null);
  const alerts = useQuery(emrQueries.alerts(patientId, showAll));
  const dnr = deactivating?.type === 'Dnr';

  const deactivate = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => emrApi.deactivateAlert(id, reason),
    onSuccess: (saved) => {
      setDeactivating(null);
      const asked = askedForApproval(saved);
      if (asked) {
        void queryClient.invalidateQueries({ queryKey: approvalKeys.all });
        notify.success(
          'Asked for approval',
          'A second doctor decides whether DNR comes off; until then it stays on the banner and the wristband.',
        );
      } else {
        notify.success('Alert removed from the banner');
      }
      void queryClient.invalidateQueries({ queryKey: emrKeys.patient(patientId) });
    },
    onError: (error) => notify.error(error, 'Could not deactivate the alert'),
  });

  return (
    <>
      <div className={styles.toolbar}>
        {canManage && (
          <Button appearance="primary" icon={<ShieldErrorRegular />} onClick={() => setRaising(true)}>
            Add alert
          </Button>
        )}
        <Switch checked={showAll} onChange={(_, d) => setShowAll(d.checked)} label="Show history" />
      </div>
      <DataTable
        ariaLabel="Patient alerts"
        rows={alerts.data}
        loading={alerts.isLoading}
        error={alerts.error}
        onRetry={() => void alerts.refetch()}
        getRowId={(a) => a.id}
        size="small"
        columns={[
          {
            key: 'title',
            header: 'Alert',
            render: (a) => (
              <span>
                <Text weight="semibold">{a.title}</Text>
                {a.detail && <Caption1 block>{a.detail}</Caption1>}
              </span>
            ),
          },
          {
            key: 'severity',
            header: 'Level',
            render: (a) => <StatusBadge status={a.severity} tone={severityTone(a.severity)} />,
          },
          { key: 'from', header: 'Since', priority: 'low', render: (a) => formatDate(a.effectiveFrom) },
          {
            key: 'until',
            header: 'Until',
            priority: 'low',
            render: (a) => (a.expiresOn ? formatDateOnly(a.expiresOn) : '—'),
          },
          {
            key: 'status',
            header: 'Status',
            render: (a) =>
              a.isActive ? (
                <span>
                  <StatusBadge status={a.isCurrent ? 'Active' : 'Expired'} />
                  {a.pendingChange && (
                    <Caption1 block className={styles.muted}>
                      Asked to take off by {a.pendingChange.requestedBy}: waiting for a second doctor
                    </Caption1>
                  )}
                </span>
              ) : (
                <span>
                  <StatusBadge status="Inactive" tone="informative" />
                  {a.deactivationReason && (
                    <Caption1 block className={styles.muted}>
                      {a.deactivationReason}
                    </Caption1>
                  )}
                </span>
              ),
          },
        ]}
        rowActions={
          canManage
            ? (a) =>
                !a.isActive ? null : a.type !== 'Dnr' ? (
                  <Button size="small" onClick={() => setDeactivating(a)}>
                    Deactivate
                  </Button>
                ) : a.pendingChange ? (
                  <Text size={200}>Asked for approval</Text>
                ) : canDecideDnr ? (
                  <Button size="small" onClick={() => setDeactivating(a)}>
                    Ask to take off
                  </Button>
                ) : null
            : undefined
        }
        emptyTitle={showAll ? 'No alerts recorded' : 'No active alerts'}
        emptyDescription="DNR, fall risk, isolation, infection-control and pregnancy alerts show on the patient banner on every clinical screen."
      />
      <RaiseAlertDialog patientId={patientId} open={raising} onClose={() => setRaising(false)} />
      <ReasonDialog
        open={deactivating !== null}
        title={dnr ? 'Ask to take Do Not Resuscitate off?' : `Deactivate "${deactivating?.title ?? ''}"?`}
        description={
          dnr
            ? 'Taking DNR off overrides a documented end-of-life decision, so a second doctor agrees first. Until then it stays on the banner and the wristband.'
            : 'The alert is removed from the banner. It stays in the history with your reason.'
        }
        confirmLabel={dnr ? 'Ask for approval' : 'Deactivate'}
        destructive
        busy={deactivate.isPending}
        onConfirm={(reason) => deactivating && deactivate.mutate({ id: deactivating.id, reason })}
        onCancel={() => setDeactivating(null)}
      />
    </>
  );
}
