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
  Spinner,
} from '@fluentui/react-components';
import { useNotify, useUnsavedChanges, useValuesChanged } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys, type StatutoryRateSetDto } from './api';
import {
  firstOfMonth,
  rateFormOf,
  rateRequestOf,
  rateSetInForce,
  validateRateForm,
  withEffectiveMonth,
  type RateFormValues,
} from './statutoryRates';

/**
 * A notified change to the PF, ESI, EPS or EDLI rates and ceilings, from the first of a month (payroll set-up). A new one
 * starts from the saved set in force for the month chosen (the latest saved change before a month is chosen), so the rates
 * not being changed are kept; a payroll month uses the set in force for it.
 */
export function StatutoryRateDialog({
  set,
  defaults,
  changes,
  onClose,
}: {
  /** The saved change to edit, or null for a new one. */
  set: StatutoryRateSetDto | null;
  defaults: StatutoryRateSetDto;
  /** The saved changes, which a new one starts from. */
  changes: readonly StatutoryRateSetDto[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [values, setValues] = useState<RateFormValues>(() => rateFormOf(set, rateSetInForce(changes, defaults, '')));
  const [busy, setBusy] = useState(false);
  const problems = validateRateForm(values);
  const patch = (change: Partial<RateFormValues>) => setValues((prev) => ({ ...prev, ...change }));

  const save = async () => {
    setBusy(true);
    try {
      await hrApi.saveStatutoryRates(firstOfMonth(values.effectiveMonth), rateRequestOf(values, set?.version ?? null));
      notify.success('Rates saved', 'Payroll uses them from that month. The change is recorded in the audit trail.');
      void queryClient.invalidateQueries({ queryKey: hrKeys.payroll });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the rates');
    } finally {
      setBusy(false);
    }
  };

  const guard = useUnsavedChanges({ dirty: useValuesChanged(values), busy, onClose });
  const number = (name: keyof RateFormValues, label: string, hint?: string) => (
    <Field label={label} required hint={hint}>
      <Input
        type="number"
        min={0}
        value={values[name]}
        onChange={(_, d) => patch({ [name]: d.value })}
        aria-label={label}
      />
    </Field>
  );

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 760, width: '100%' }}>
        <DialogBody>
          <DialogTitle>{set ? 'Edit rates and ceilings' : 'Add a notified change'}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <MessageBar intent="warning">
              <MessageBarBody>
                <MessageBarTitle>Use what was notified</MessageBarTitle>
                Use the rates and ceilings as notified. A payroll month uses the set in force on its first day; a month
                already processed keeps what it computed until it is processed again.
              </MessageBarBody>
            </MessageBar>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(200px, 1fr))', gap: 12 }}>
              <Field label="Applies from" required hint="Takes effect on the first of this month.">
                <Input
                  type="month"
                  value={values.effectiveMonth}
                  disabled={set !== null}
                  onChange={(_, d) => setValues((prev) => withEffectiveMonth(prev, d.value, changes, defaults))}
                  aria-label="Applies from"
                />
              </Field>
              {number('pfWageCeiling', 'PF wage ceiling (₹)')}
              {number('pfEmployeePercent', 'PF employee rate (%)')}
              {number('pfEmployerPercent', 'PF employer rate (%)')}
              {number('esiWageCeiling', 'ESI wage ceiling (₹)')}
              {number('esiDisabilityWageCeiling', 'ESI ceiling, person with a disability (₹)')}
              {number('esiEmployeePercent', 'ESI employee rate (%)')}
              {number('esiEmployerPercent', 'ESI employer rate (%)')}
              {number('epsWageCeiling', 'EPS wage ceiling (₹)', 'The ECR.')}
              {number('edliWageCeiling', 'EDLI wage ceiling (₹)', 'The ECR.')}
              {number('epsPercent', 'EPS rate (%)', 'Taken from the employer share.')}
            </div>
            <Field label="Notes" hint="For example the notification this follows.">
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
              Save rates
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
