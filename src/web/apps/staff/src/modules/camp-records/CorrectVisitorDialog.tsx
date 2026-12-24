import { Button, Dialog, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { DeleteRegular } from '@fluentui/react-icons';
import { sameValues, useNotify, useUnsavedChanges } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ReasonDialog } from '@/modules/emr/ui';
import { campKeys } from '@/modules/pharmacy/camps';
import { CampVisitorForm } from './CampVisitorForm';
import { campVisitorApi, toRequest, type CampVisitorSaved, type VisitorValues } from './campVisitors';

/** What a correction starts from: the record as an administrator opened it, or what whoever entered it has just typed. */
export interface VisitorToCorrect {
  id: string;
  serialNumber: number;
  version: number;
  values: VisitorValues;
  aadhaarLast4: string | null;
}

/** Corrects a person's details, or adds the vital signs taken after they were recorded. */
export function CorrectVisitorDialog({
  visitor,
  canTakeOff = false,
  onSaved,
  onClose,
}: {
  visitor: VisitorToCorrect;
  /** Offers "Entered in error": the administration's, and only while the camp is open. */
  canTakeOff?: boolean;
  onSaved?: (saved: CampVisitorSaved, values: VisitorValues) => void;
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const changed = () => void queryClient.invalidateQueries({ queryKey: campKeys.all });
  const [values, setValues] = useState<VisitorValues>(visitor.values);
  const [removing, setRemoving] = useState(false);
  const save = useMutation({
    mutationFn: () =>
      campVisitorApi.correct(visitor.id, toRequest(values.person, values.vitals, { version: visitor.version })),
    onSuccess: (result) => {
      const critical = result.flags.filter((f) => f.severity === 'Critical').map((f) => f.message);
      if (critical.length > 0) {
        notify.warning(`No. ${result.serialNumber} saved`, `${critical.join('; ')}. Show the camp doctor now.`);
      } else {
        notify.success(`No. ${result.serialNumber} saved`);
      }
      onSaved?.(result, values);
      changed();
      onClose();
    },
  });
  const remove = useMutation({
    mutationFn: (reason: string) => campVisitorApi.enteredInError(visitor.id, reason, visitor.version),
    onSuccess: () => {
      notify.success(`No. ${visitor.serialNumber} taken off the camp`);
      changed();
      onClose();
    },
    onError: (error) => notify.error(error, 'Nothing was changed'),
  });
  const guard = useUnsavedChanges({ dirty: !sameValues(values, visitor.values), busy: save.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 880, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>
            Edit No. {visitor.serialNumber}, {visitor.values.person.name}
          </DialogTitle>
          <DialogContent>
            <CampVisitorForm
              values={values}
              onChange={(next) => {
                setValues(next);
                if (save.error) save.reset();
              }}
              onSave={() => save.mutate()}
              busy={save.isPending}
              error={save.error}
              saveLabel="Save"
              aadhaarOnFile={visitor.aadhaarLast4}
              extraActions={
                <>
                  {canTakeOff && (
                    <Button icon={<DeleteRegular />} onClick={() => setRemoving(true)} disabled={save.isPending}>
                      Entered in error
                    </Button>
                  )}
                  <Button onClick={guard.requestClose} disabled={save.isPending}>
                    Cancel
                  </Button>
                </>
              }
            />
          </DialogContent>
        </DialogBody>
        {guard.dialogs}
        <ReasonDialog
          open={removing}
          title={`Take No. ${visitor.serialNumber} off this camp?`}
          description="For a person entered twice or by mistake. They are no longer counted; the entry and your reason are kept."
          confirmLabel="Take off"
          destructive
          busy={remove.isPending}
          onConfirm={(reason) => remove.mutate(reason)}
          onCancel={() => setRemoving(false)}
        />
      </DialogSurface>
    </Dialog>
  );
}
