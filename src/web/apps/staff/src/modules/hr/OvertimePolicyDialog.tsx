import {
  Button,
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
  MessageBarTitle,
  Select,
  Spinner,
} from '@fluentui/react-components';
import { useNotify, useUnsavedChanges, useValuesChanged } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys, type OvertimePolicyDto, type OvertimeTermsDto } from './api';
import {
  belowStatutoryRate,
  BLOCK_CHOICES,
  policyRequestOf,
  validatePolicyForm,
  type PolicyFormValues,
} from './overtime';

/**
 * A new version of the overtime terms from the first of a month. A version is added and never edited, so what was paid stays
 * explainable; it starts from the terms in force so the values not being changed are kept.
 */
export function OvertimePolicyDialog({
  inForce,
  versions,
  onClose,
}: {
  inForce: OvertimeTermsDto;
  versions: readonly OvertimePolicyDto[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [values, setValues] = useState<PolicyFormValues>({
    effectiveMonth: '',
    standardMonthlyHours: String(inForce.standardMonthlyHours),
    rateMultiplier: String(inForce.rateMultiplier),
    blockMinutes: String(inForce.blockMinutes),
    applyWithinDays: String(inForce.applyWithinDays),
    notes: '',
  });
  const [busy, setBusy] = useState(false);
  const problems = validatePolicyForm(values, versions);
  const patch = (change: Partial<PolicyFormValues>) => setValues((prev) => ({ ...prev, ...change }));

  const save = async () => {
    setBusy(true);
    try {
      await hrApi.addOvertimePolicy(policyRequestOf(values));
      notify.success(
        'Overtime terms saved',
        'Payroll and applications use them from that month. The change is recorded in the audit trail.',
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.payroll });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the overtime terms');
    } finally {
      setBusy(false);
    }
  };

  const guard = useUnsavedChanges({ dirty: useValuesChanged(values), busy, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640, width: '100%' }}>
        <DialogBody>
          <DialogTitle>Add a version of the overtime terms</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <MessageBar intent="info" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>Added, never edited</MessageBarTitle>
                To change the terms later, add a version from a later month. Overtime already paid keeps the terms it
                was paid on.
              </MessageBarBody>
            </MessageBar>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(200px, 1fr))', gap: 12 }}>
              <Field label="Applies from" required hint="Takes effect on the first of this month.">
                <Input
                  type="month"
                  value={values.effectiveMonth}
                  onChange={(_, d) => patch({ effectiveMonth: d.value })}
                  aria-label="Applies from"
                />
              </Field>
              <Field
                label="Standard hours of a month"
                required
                hint="The hourly wage is the monthly wage divided by this."
              >
                <Input
                  type="number"
                  min={100}
                  max={300}
                  value={values.standardMonthlyHours}
                  onChange={(_, d) => patch({ standardMonthlyHours: d.value })}
                  aria-label="Standard hours of a month"
                />
              </Field>
              <Field label="Rate multiple of the hourly wage" required hint="2 means twice the hourly wage.">
                <Input
                  type="number"
                  min={1}
                  max={4}
                  step={0.25}
                  value={values.rateMultiplier}
                  onChange={(_, d) => patch({ rateMultiplier: d.value })}
                  aria-label="Rate multiple of the hourly wage"
                />
              </Field>
              <Field label="Pay in blocks of (minutes)" required hint="A part block is not paid.">
                <Select
                  value={values.blockMinutes}
                  onChange={(_, d) => patch({ blockMinutes: d.value })}
                  aria-label="Pay in blocks of (minutes)"
                >
                  {BLOCK_CHOICES.map((b) => (
                    <option key={b} value={b}>
                      {b}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label="Apply within (days)" required hint="How long after the day worked it can be applied for.">
                <Input
                  type="number"
                  min={0}
                  max={31}
                  value={values.applyWithinDays}
                  onChange={(_, d) => patch({ applyWithinDays: d.value })}
                  aria-label="Apply within (days)"
                />
              </Field>
            </div>
            {belowStatutoryRate(values.rateMultiplier) && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Below the statutory minimum</MessageBarTitle>
                  Twice the hourly wage is the statutory minimum for covered employees under the Code on Wages, 2019
                  (section 14). Use less only for staff the Code does not cover.
                </MessageBarBody>
              </MessageBar>
            )}
            <Field label="Notes" hint="For example the decision this follows.">
              <Input
                value={values.notes}
                maxLength={500}
                onChange={(_, d) => patch({ notes: d.value })}
                aria-label="Notes"
              />
            </Field>
            {problems.length > 0 && values.effectiveMonth !== '' && (
              <MessageBar intent="error" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Cannot be saved yet</MessageBarTitle>
                  <ul style={{ margin: 0, paddingLeft: 18 }}>
                    {problems.map((p) => (
                      <li key={p}>{p}</li>
                    ))}
                  </ul>
                </MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || problems.length > 0}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => void save()}
            >
              Save terms
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
