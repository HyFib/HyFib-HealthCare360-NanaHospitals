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
  Radio,
  RadioGroup,
  Select,
  Text,
  Textarea,
} from '@fluentui/react-components';
import { formatDateTime, formatPhone } from '@hc360/core';
import { FormGrid, useNotify, useUnsavedChanges, useValuesChanged } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Detail, DetailGrid } from '@/modules/hr/shared/DetailGrid';
import { hospitalVisitApi, type VisitorPassDto } from './api';
import {
  emptyVisit,
  passKindLabel,
  phoneProblem,
  toVisitRequest,
  usualHours,
  visitIsComplete,
  type HospitalVisitForm,
} from './hospitalVisits';

const ID_PROOFS = ['Driving licence', 'Voter ID', 'PAN card', 'Company ID', 'Other'];
const VALID_HOURS = [2, 4, 8, 12, 24, 48, 72, 168];

const hoursLabel = (hours: number) => (hours < 24 ? `${hours} hours` : `${hours / 24} day${hours > 24 ? 's' : ''}`);

/** Records someone who came to meet the management, or for repair work, and prints their pass. */
export function RecordHospitalVisitDialog({
  onClose,
  onRecorded,
}: {
  onClose: () => void;
  onRecorded: (pass: VisitorPassDto) => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [form, setForm] = useState<HospitalVisitForm>(emptyVisit);
  const set = (patch: Partial<HospitalVisitForm>) => setForm((current) => ({ ...current, ...patch }));
  const repair = form.kind === 'Repair';

  const record = useMutation({
    mutationFn: async (): Promise<VisitorPassDto> => {
      const body = toVisitRequest(form);
      const created = await hospitalVisitApi.record(body);
      // The server returns the identifiers; the rest of the printable pass comes from what was entered.
      return {
        id: created.id,
        passNumber: created.passNumber,
        kind: body.kind,
        visitorName: body.visitorName,
        organisation: body.organisation,
        phone: body.phone,
        personToMeet: body.personToMeet,
        purpose: body.purpose,
        location: body.location,
        idProofType: body.idProofType,
        patientId: null,
        patientName: null,
        patientUhid: null,
        relation: null,
        idProofLast4: null,
        isAttendant: false,
        validFrom: new Date().toISOString(),
        validUntil: created.validUntil,
        status: 'Active',
        checkedOutAt: null,
        workDone: null,
        workFinished: null,
        issuedBy: null,
      };
    },
    onSuccess: (pass) => {
      notify.success('Visit recorded', pass.passNumber);
      void queryClient.invalidateQueries({ queryKey: ['front-office'] });
      onRecorded(pass);
    },
    onError: (error) => notify.error(error, 'Could not record the visit'),
  });

  const guard = useUnsavedChanges({ dirty: useValuesChanged(form), busy: record.isPending, onClose });
  const phoneMessage = phoneProblem(form.phone);

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <DialogBody>
          <DialogTitle>Record a management or repair visit</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Field
              label="They came for"
              hint="For someone who meets the management about repair work, choose Repair work and enter whom they met."
            >
              <RadioGroup
                layout="horizontal"
                value={form.kind}
                onChange={(_, d) => {
                  const kind = d.value as HospitalVisitForm['kind'];
                  set({ kind, validHours: usualHours(kind) });
                }}
              >
                <Radio value="Management" label="Meeting the management" />
                <Radio value="Repair" label="Repair work" />
              </RadioGroup>
            </Field>
            <FormGrid columns={2}>
              <Field label="Visitor name" required>
                <Input
                  value={form.visitorName}
                  onChange={(_, d) => set({ visitorName: d.value })}
                  maxLength={200}
                  autoFocus
                />
              </Field>
              <Field label="Company or organisation">
                <Input value={form.organisation} onChange={(_, d) => set({ organisation: d.value })} maxLength={200} />
              </Field>
              <Field
                label="Phone"
                validationMessage={phoneMessage}
                validationState={phoneMessage === undefined ? 'none' : 'error'}
              >
                <Input type="tel" value={form.phone} onChange={(_, d) => set({ phone: d.value })} />
              </Field>
              <Field label={repair ? 'Called or met by' : 'Came to meet'} required={!repair}>
                <Input
                  value={form.personToMeet}
                  onChange={(_, d) => set({ personToMeet: d.value })}
                  maxLength={200}
                  placeholder="Name or post"
                />
              </Field>
              <Field label={repair ? 'What needs repair' : 'Purpose'} required>
                <Input
                  value={form.purpose}
                  onChange={(_, d) => set({ purpose: d.value })}
                  maxLength={200}
                  placeholder={repair ? 'e.g. AC not cooling' : undefined}
                />
              </Field>
              <Field label={repair ? 'Place of work' : 'Place'} required={repair}>
                <Input
                  value={form.location}
                  onChange={(_, d) => set({ location: d.value })}
                  maxLength={128}
                  placeholder={repair ? 'e.g. Ward 3, pump room' : undefined}
                />
              </Field>
              <Field label="ID proof">
                <Select value={form.idProofType} onChange={(_, d) => set({ idProofType: d.value })}>
                  <option value="">None</option>
                  {ID_PROOFS.map((proof) => (
                    <option key={proof} value={proof}>
                      {proof}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label="ID number" hint="Only the last 4 characters are kept">
                <Input
                  value={form.idProofNumber}
                  onChange={(_, d) => set({ idProofNumber: d.value })}
                  maxLength={32}
                  disabled={!form.idProofType}
                />
              </Field>
              <Field label="Valid for">
                <Select value={String(form.validHours)} onChange={(_, d) => set({ validHours: Number(d.value) })}>
                  {VALID_HOURS.map((hours) => (
                    <option key={hours} value={hours}>
                      {hoursLabel(hours)}
                    </option>
                  ))}
                </Select>
              </Field>
            </FormGrid>
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={!visitIsComplete(form) || record.isPending}
              onClick={() => record.mutate()}
            >
              Save and print
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

/** The repair person leaves: what they did, and whether someone has to come again. */
export function RepairDoneDialog({ pass, onClose }: { pass: VisitorPassDto; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [workDone, setWorkDone] = useState('');
  const [finished, setFinished] = useState<'yes' | 'no' | ''>('');
  const save = useMutation({
    mutationFn: () => hospitalVisitApi.repairDone(pass.id, { workDone: workDone.trim(), finished: finished === 'yes' }),
    onSuccess: () => {
      notify.success('Work recorded, visitor checked out', pass.passNumber);
      void queryClient.invalidateQueries({ queryKey: ['front-office'] });
      onClose();
    },
    onError: (error) => notify.error(error, 'Could not record the work'),
  });
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ workDone, finished }),
    busy: save.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>Work done by {pass.visitorName}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Text>
              Needed: {pass.purpose}
              {pass.location ? ` (${pass.location})` : ''}
            </Text>
            <Field label="What was done" required>
              <Textarea
                value={workDone}
                onChange={(_, d) => setWorkDone(d.value)}
                maxLength={1000}
                rows={3}
                resize="vertical"
                autoFocus
              />
            </Field>
            <Field label="Is the work finished?" required>
              <RadioGroup
                layout="horizontal"
                value={finished}
                onChange={(_, d) => setFinished(d.value as 'yes' | 'no')}
              >
                <Radio value="yes" label="Yes" />
                <Radio value="no" label="No, someone has to come again" />
              </RadioGroup>
            </Field>
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={!workDone.trim() || finished === '' || save.isPending}
              onClick={() => save.mutate()}
            >
              Save and check out
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

/** Everything recorded about a management or repair visit. */
export function HospitalVisitDetailsDialog({ pass, onClose }: { pass: VisitorPassDto; onClose: () => void }) {
  const repair = pass.kind === 'Repair';
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <DialogBody>
          <DialogTitle>
            {passKindLabel(pass)}, {pass.passNumber}
          </DialogTitle>
          <DialogContent>
            <DetailGrid>
              <Detail label="Visitor">{pass.visitorName}</Detail>
              <Detail label="Company or organisation">{pass.organisation}</Detail>
              <Detail label="Phone">{pass.phone && formatPhone(pass.phone)}</Detail>
              <Detail label={repair ? 'Called or met by' : 'Came to meet'}>{pass.personToMeet}</Detail>
              <Detail label={repair ? 'What needed repair' : 'Purpose'}>{pass.purpose}</Detail>
              <Detail label={repair ? 'Place of work' : 'Place'}>{pass.location}</Detail>
              <Detail label="ID proof">
                {pass.idProofType && `${pass.idProofType}${pass.idProofLast4 ? `, ending ${pass.idProofLast4}` : ''}`}
              </Detail>
              <Detail label="Came in">{formatDateTime(pass.validFrom)}</Detail>
              <Detail label="Left">{pass.checkedOutAt && formatDateTime(pass.checkedOutAt)}</Detail>
              {repair && <Detail label="What was done">{pass.workDone}</Detail>}
              {repair && (
                <Detail label="Work finished">
                  {pass.workFinished === null ? null : pass.workFinished ? 'Yes' : 'No, someone has to come again'}
                </Detail>
              )}
              <Detail label="Recorded by">{pass.issuedBy}</Detail>
            </DetailGrid>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>Close</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
