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
import { humanize, todayIso } from '@hc360/core';
import { useNotify, useUnsavedChanges, useValuesChanged } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys, type MinimumWageDto, type ProfessionalTaxScheduleDto } from './api';
import { STAFF_CATEGORIES, type StaffCategory } from './labels';
import {
  firstOfMonth,
  minimumWageWaitsNote,
  monthOf,
  savedMinimumWage,
  validateMinimumWageForm,
  type MinimumWageFormValues,
} from './statutoryRates';

/**
 * A state's minimum monthly wage for a staff category, from the first of a month. A minimum that is lowered, or that
 * reaches a payroll not yet approved, is asked for: someone else who approves payroll decides it.
 */
export function MinimumWageDialog({
  row,
  rows,
  states,
  onClose,
}: {
  /** The saved row to change, or null for a new one. */
  row: MinimumWageDto | null;
  rows: readonly MinimumWageDto[];
  /** The states professional tax is set up for: the same state codes the salary structures carry. */
  states: readonly ProfessionalTaxScheduleDto[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [values, setValues] = useState<MinimumWageFormValues>(() => ({
    stateCode: row?.stateCode ?? states[0]?.stateCode ?? '',
    category: row?.category ?? 'Support',
    effectiveMonth: row ? monthOf(row.effectiveFrom) : '',
    monthlyWage: row ? String(row.monthlyWage) : '',
    notes: row?.notes ?? '',
  }));
  const [busy, setBusy] = useState(false);
  const problems = validateMinimumWageForm(values);
  const saved = savedMinimumWage(rows, values.stateCode, values.category, values.effectiveMonth);
  const waits = problems.length === 0 ? minimumWageWaitsNote(rows, values, monthOf(todayIso())) : null;
  const patch = (change: Partial<MinimumWageFormValues>) => setValues((prev) => ({ ...prev, ...change }));

  const save = async () => {
    setBusy(true);
    try {
      const asked = await hrApi.saveMinimumWage(
        values.stateCode,
        values.category as StaffCategory,
        firstOfMonth(values.effectiveMonth),
        {
          monthlyWage: Number(values.monthlyWage),
          notes: values.notes.trim() || null,
          version: saved?.version ?? null,
        },
      );
      if (asked) {
        notify.info(
          'Asked for approval',
          'Someone else who approves payroll decides it; the minimum wage stays as it is until then.',
        );
      } else {
        notify.success('Minimum wage saved', 'The change is recorded in the audit trail.');
      }
      void queryClient.invalidateQueries({ queryKey: hrKeys.payroll });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the minimum wage');
    } finally {
      setBusy(false);
    }
  };

  const guard = useUnsavedChanges({ dirty: useValuesChanged(values), busy, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 560, width: '100%' }}>
        <DialogBody>
          <DialogTitle>{row ? 'Change a minimum wage' : 'Set a minimum wage'}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <MessageBar intent="info" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>Per state</MessageBarTitle>
                Minimum wages are notified per state. A payslip is compared with the minimum of the state on the
                employee&apos;s salary structure (its professional-tax state) and the category of the designation.
              </MessageBarBody>
            </MessageBar>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(200px, 1fr))', gap: 12 }}>
              <Field label="State" required>
                <Select
                  value={values.stateCode}
                  disabled={row !== null}
                  onChange={(_, d) => patch({ stateCode: d.value })}
                  aria-label="State"
                >
                  <option value="">Choose a state</option>
                  {states.map((s) => (
                    <option key={s.stateCode} value={s.stateCode}>
                      {s.stateName} ({s.stateCode})
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label="Staff category" required>
                <Select
                  value={values.category}
                  disabled={row !== null}
                  onChange={(_, d) => patch({ category: d.value })}
                  aria-label="Staff category"
                >
                  {STAFF_CATEGORIES.map((c) => (
                    <option key={c} value={c}>
                      {humanize(c)}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label="Applies from" required hint="Takes effect on the first of this month.">
                <Input
                  type="month"
                  value={values.effectiveMonth}
                  disabled={row !== null}
                  onChange={(_, d) => patch({ effectiveMonth: d.value })}
                  aria-label="Applies from"
                />
              </Field>
              <Field label="Minimum monthly wage (₹)" required hint="0 means none from then on.">
                <Input
                  type="number"
                  min={0}
                  value={values.monthlyWage}
                  onChange={(_, d) => patch({ monthlyWage: d.value })}
                  aria-label="Minimum monthly wage (₹)"
                />
              </Field>
            </div>
            <Field label="Notes" hint="For example the notification this follows.">
              <Input
                value={values.notes}
                maxLength={500}
                onChange={(_, d) => patch({ notes: d.value })}
                aria-label="Notes"
              />
            </Field>
            {waits && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Waits for a second approver</MessageBarTitle>
                  {waits}
                </MessageBarBody>
              </MessageBar>
            )}
            {problems.length > 0 && values.effectiveMonth !== '' && values.monthlyWage !== '' && (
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
              {waits ? 'Ask for approval' : 'Save minimum wage'}
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
