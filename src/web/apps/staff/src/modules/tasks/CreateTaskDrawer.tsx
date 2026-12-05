import { Combobox, Field, Input, Option, Select, Textarea } from '@fluentui/react-components';
import { isApiError } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { EditorDrawer } from '@/modules/hr/shared/EditorDrawer';
import { UserPicker } from '@/modules/hr/shared/UserPicker';
import type { PickedUser } from '@/modules/hr/shared/users';
import { PatientPicker, type PickedPatient } from '@/modules/patients/PatientPicker';
import { PRIORITY_LABEL, taskKeys, tasksApi, type TaskPriority } from './api';

/** Roles whose queues a manual task is usually left in; any role name may be typed. */
const QUEUE_ROLES = ['Nurse', 'Doctor', 'Pharmacist', 'Cashier', 'FrontOffice', 'Housekeeping', 'LabTechnician'];

/** A due time typed as local time, sent as an instant; empty when none was given. */
function toInstant(local: string): string | null {
  return local ? new Date(local).toISOString() : null;
}

/**
 * Raise a task by hand: for a person, or for a role's queue (anyone in it may take it). Naming a patient is optional and
 * is checked by the server against who may open that patient's record.
 */
export function CreateTaskDrawer({ onClose, onCreated }: { onClose: () => void; onCreated: (id: string) => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [priority, setPriority] = useState<TaskPriority>('Normal');
  const [person, setPerson] = useState<PickedUser | null>(null);
  const [role, setRole] = useState('');
  const [patient, setPatient] = useState<PickedPatient | null>(null);
  const [due, setDue] = useState('');
  const [problem, setProblem] = useState<string | null>(null);

  const create = useMutation({
    mutationFn: () =>
      tasksApi.create({
        title: title.trim(),
        description: description.trim() || null,
        priority,
        assigneeUserId: person?.id ?? null,
        assigneeRole: person ? null : role.trim() || null,
        departmentId: null,
        patientId: patient?.id ?? null,
        dueAt: toInstant(due),
      }),
    onSuccess: (id) => {
      void queryClient.invalidateQueries({ queryKey: taskKeys.all });
      notify.success('Task created');
      onCreated(id);
    },
    onError: (error) => {
      if (isApiError(error) && error.status === 422) {
        setProblem(error.userMessage);
      } else {
        notify.error(error, 'Could not create the task');
      }
    },
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!title.trim()) {
      setProblem('Enter what has to be done.');
      return;
    }
    if (!person && !role.trim()) {
      setProblem('Choose a person or a role queue.');
      return;
    }
    setProblem(null);
    create.mutate();
  };

  return (
    <EditorDrawer
      open
      title="New task"
      dirty={title !== '' || description !== ''}
      onClose={onClose}
      onSubmit={submit}
      busy={create.isPending}
      submitLabel="Create"
    >
      <Field label="What has to be done" required validationMessage={problem ?? undefined}>
        <Input value={title} onChange={(_, d) => setTitle(d.value)} maxLength={200} autoFocus />
      </Field>
      <Field label="Details">
        <Textarea value={description} onChange={(_, d) => setDescription(d.value)} rows={3} maxLength={1000} />
      </Field>
      <Field label="Priority">
        <Select value={priority} onChange={(_, d) => setPriority(d.value as TaskPriority)}>
          {(Object.keys(PRIORITY_LABEL) as TaskPriority[]).map((p) => (
            <option key={p} value={p}>
              {PRIORITY_LABEL[p]}
            </option>
          ))}
        </Select>
      </Field>
      <UserPicker label="Assign to a person" value={person} onChange={setPerson} />
      <Field label="Or to a role queue" hint="Anyone with this role may take it.">
        <Combobox
          freeform
          disabled={person !== null}
          value={role}
          selectedOptions={role ? [role] : []}
          onChange={(event) => setRole(event.target.value)}
          onOptionSelect={(_, d) => setRole(d.optionValue ?? '')}
        >
          {QUEUE_ROLES.map((r) => (
            <Option key={r} value={r}>
              {r}
            </Option>
          ))}
        </Combobox>
      </Field>
      <PatientPicker value={patient} onChange={setPatient} label="Patient (optional)" />
      <Field label="Due">
        <Input type="datetime-local" value={due} onChange={(_, d) => setDue(d.value)} />
      </Field>
    </EditorDrawer>
  );
}
