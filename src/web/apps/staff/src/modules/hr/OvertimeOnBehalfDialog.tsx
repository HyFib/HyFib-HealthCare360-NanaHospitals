import { Caption1, Dialog, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { CloseRequestScope, useCloseRequests, useNotify } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys } from './api';
import { EmployeePicker, type PickedEmployee } from './EmployeePicker';
import { OvertimeApplyForm } from './OvertimeApplyForm';

/**
 * HR applies for an employee's overtime (they cannot, or forgot). It still needs both approvals, and neither HR who asked
 * nor the employee can approve it.
 */
export function OvertimeOnBehalfDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const closing = useCloseRequests({ onClose });
  return (
    <Dialog open={open} onOpenChange={closing.onOpenChange}>
      <DialogSurface style={{ maxWidth: 680 }}>
        <CloseRequestScope value={closing}>{open && <Body onClose={onClose} />}</CloseRequestScope>
      </DialogSurface>
    </Dialog>
  );
}

function Body({ onClose }: { onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [picked, setPicked] = useState<PickedEmployee | null>(null);
  return (
    <DialogBody>
      <DialogTitle>Raise overtime for an employee</DialogTitle>
      <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
        <EmployeePicker value={picked} onChange={setPicked} required autoFocus />
        {picked ? (
          <OvertimeApplyForm
            submitLabel="Send for approval"
            onCancel={onClose}
            submit={async (request) => {
              await hrApi.raiseOvertimeOnBehalf({ ...request, employeeId: picked.id });
              notify.success('Overtime raised', `${picked.name} · waiting for Operations`);
              void queryClient.invalidateQueries({ queryKey: hrKeys.overtime });
              void queryClient.invalidateQueries({ queryKey: hrKeys.me });
              onClose();
            }}
          />
        ) : (
          <Caption1>Choose the employee the overtime is for.</Caption1>
        )}
      </DialogContent>
    </DialogBody>
  );
}
