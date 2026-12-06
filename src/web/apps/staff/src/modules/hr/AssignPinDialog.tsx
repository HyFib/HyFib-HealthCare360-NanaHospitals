import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Spinner,
} from '@fluentui/react-components';
import { isApiError } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys, hrQueries } from '@/modules/hr/api';
import { EmployeePicker, type PickedEmployee } from '@/modules/hr/EmployeePicker';
import { withBiometricPin } from '@/modules/hr/employeeModel';

/**
 * Gives a terminal number (biometric PIN) no employee has to the employee it belongs to: their punches with it, earlier
 * ones included, are linked to them (INT-BIO). Opened from punches with an unknown number and from the people on a
 * terminal.
 */
export function AssignPinDialog({
  pin,
  punchCount,
  nameOnTerminal,
  onClose,
}: {
  pin: string;
  /** Punches with this number waiting for an employee. */
  punchCount: number;
  /** The name typed on the terminal, to help find the employee. */
  nameOnTerminal?: string | null;
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [employee, setEmployee] = useState<PickedEmployee | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const assign = async () => {
    if (!employee) {
      setError('Choose the employee.');
      return;
    }
    setBusy(true);
    try {
      const detail = await queryClient.fetchQuery(hrQueries.employee(employee.id));
      await hrApi.updateEmployee(detail.id, withBiometricPin(detail, pin));
      notify.success(
        'PIN assigned',
        punchCount > 0
          ? `${pin} → ${employee.name}. Recompute attendance for the days concerned.`
          : `${pin} → ${employee.name}.`,
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.all });
      onClose();
    } catch (err) {
      if (isApiError(err) && err.code === 'employee.pin_in_use') {
        setError(err.userMessage);
      } else {
        notify.error(err, 'Could not assign the PIN');
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>Assign PIN {pin}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <EmployeePicker
              value={employee}
              onChange={setEmployee}
              required
              autoFocus
              validationMessage={error ?? undefined}
            />
            <MessageBar intent="info">
              <MessageBarBody>
                {nameOnTerminal ? `On the terminal as ${nameOnTerminal}. ` : ''}
                The employee's terminal PIN is changed to {pin}.
                {punchCount > 0 ? ` Their ${punchCount} earlier punch(es) are linked to them.` : ''}
              </MessageBarBody>
            </MessageBar>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !employee}
              // Keeps focus while busy (a disabled button drops it); a click meanwhile is ignored.
              disabledFocusable={busy}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => !busy && void assign()}
            >
              Assign PIN
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
