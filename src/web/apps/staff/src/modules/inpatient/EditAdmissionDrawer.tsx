import {
  Button,
  Caption1,
  DrawerBody,
  DrawerFooter,
  DrawerHeader,
  DrawerHeaderTitle,
  OverlayDrawer,
  Spinner,
  tokens,
} from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import { isApiError, isIndianMobile, normalizePhone, todayIso } from '@hc360/core';
import {
  applyServerErrors,
  DateField,
  FormGrid,
  SelectField,
  SwitchField,
  TextAreaField,
  TextField,
  useNotify,
  useUnsavedChanges,
} from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useForm, useWatch } from 'react-hook-form';
import { z } from 'zod';
import { toOptions, useDepartments, usePractitioners } from '@/lib/lookups';
import { askedForApproval } from '@/modules/admin/api';
import { PendingGrantNotice } from '@/modules/admin/PendingGrantNotice';
import { approvalKeys } from '@/modules/approvals/api';
import { admissionApi, inpatientKeys, type AdmissionDetail } from './api';
import { AttendantAadhaarFields } from './AttendantAadhaarFields';
import { attendantAadhaarIssues } from './attendantAadhaar';
import { mlcChangeWaits } from './mlcFlag';

const schema = z
  .object({
    departmentId: z.string().nullable(),
    consultantPractitionerId: z.string().nullable(),
    provisionalDiagnosis: z.string().trim().max(500),
    expectedDischargeDate: z.string().nullable(),
    policyNumber: z
      .string()
      .trim()
      .max(64)
      .regex(/^[A-Za-z0-9/ -]*$/, "Use letters, digits, spaces, '/' or '-'."),
    removePolicy: z.boolean(),
    isMlc: z.boolean(),
    mlcNumber: z.string().trim().max(64),
    attendantName: z.string().trim().max(200),
    attendantRelation: z.string().trim().max(64),
    attendantPhone: z.string().trim(),
    attendantAadhaarNumber: z.string().trim(),
    attendantAadhaarConsent: z.boolean(),
    removeAttendantAadhaar: z.boolean(),
    notes: z.string().trim().max(1000),
    changeReason: z.string().trim().max(500),
  })
  .superRefine((v, ctx) => {
    if (!v.consultantPractitionerId) {
      ctx.addIssue({ code: 'custom', path: ['consultantPractitionerId'], message: 'Choose the consultant in charge.' });
    }
    if (v.isMlc && !v.mlcNumber) {
      ctx.addIssue({ code: 'custom', path: ['mlcNumber'], message: 'Enter the MLC number.' });
    }
    if (v.attendantPhone && !isIndianMobile(v.attendantPhone)) {
      ctx.addIssue({ code: 'custom', path: ['attendantPhone'], message: 'Enter a 10-digit mobile number.' });
    }
    if (!v.removeAttendantAadhaar) {
      attendantAadhaarIssues(v, ctx);
    }
  });

type EditValues = z.infer<typeof schema>;

/** Edit admission details. The payer is fixed at admission (changed by the insurance desk in Billing). */
export function EditAdmissionDrawer({
  admission,
  open,
  onClose,
}: {
  admission: AdmissionDetail;
  open: boolean;
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const form = useForm<EditValues>({
    resolver: zodResolver(schema),
    defaultValues: {
      departmentId: admission.departmentId,
      consultantPractitionerId: admission.consultantPractitionerId,
      provisionalDiagnosis: admission.provisionalDiagnosis ?? '',
      expectedDischargeDate: admission.expectedDischargeDate,
      policyNumber: '',
      removePolicy: false,
      isMlc: admission.isMlc,
      mlcNumber: admission.mlcNumber ?? '',
      attendantName: admission.attendantName ?? '',
      attendantRelation: admission.attendantRelation ?? '',
      attendantPhone: admission.attendantPhone ?? '',
      attendantAadhaarNumber: '',
      attendantAadhaarConsent: false,
      removeAttendantAadhaar: false,
      notes: admission.notes ?? '',
      changeReason: '',
    },
  });
  const [departmentId, isMlc, mlcNumber, attendantName, attendantAadhaarNumber] = useWatch({
    control: form.control,
    name: ['departmentId', 'isMlc', 'mlcNumber', 'attendantName', 'attendantAadhaarNumber'],
  });
  // The server takes the number off with the attendant it belongs to.
  const dropsAadhaar =
    Boolean(admission.attendantAadhaarLast4) &&
    attendantAadhaarNumber.trim() === '' &&
    attendantName.trim().toLowerCase() !== (admission.attendantName ?? '').trim().toLowerCase();
  const waits = !admission.pendingMlc && mlcChangeWaits(admission, { isMlc, mlcNumber });
  const departments = useDepartments('Clinical');
  const practitioners = usePractitioners(departmentId);

  const save = useMutation({
    mutationFn: (v: EditValues) =>
      admissionApi.update(admission.id, {
        departmentId: v.departmentId,
        consultantPractitionerId: v.consultantPractitionerId!,
        provisionalDiagnosis: v.provisionalDiagnosis || null,
        expectedDischargeDate: v.expectedDischargeDate,
        policyNumber: v.removePolicy ? '' : v.policyNumber || null,
        isMlc: v.isMlc,
        mlcNumber: v.isMlc ? v.mlcNumber : null,
        attendantName: v.attendantName || null,
        attendantRelation: v.attendantRelation || null,
        attendantPhone: v.attendantPhone ? normalizePhone(v.attendantPhone) : null,
        attendantAadhaarNumber: v.removeAttendantAadhaar ? '' : v.attendantAadhaarNumber || null,
        attendantAadhaarConsent: v.attendantAadhaarNumber !== '' && v.attendantAadhaarConsent,
        notes: v.notes || null,
        version: admission.version,
        changeReason: waits ? v.changeReason : null,
      }),
    onSuccess: (saved) => {
      const asked = askedForApproval(saved);
      if (asked) {
        void queryClient.invalidateQueries({ queryKey: approvalKeys.all });
        notify.success(
          'Asked for approval',
          `${asked.summary}. Someone who keeps the MLC register decides it; until then the stay stays medico-legal. The rest is saved.`,
        );
      } else {
        notify.success('Admission details saved');
      }
      void queryClient.invalidateQueries({ queryKey: inpatientKeys.all });
      onClose();
    },
    onError: (error) => {
      if (isApiError(error) && error.isConflict) {
        notify.error(error, 'Someone else changed this admission');
        void queryClient.invalidateQueries({ queryKey: inpatientKeys.admission(admission.id) });
        onClose();
        return;
      }
      if (!applyServerErrors(error, form.setError)) {
        notify.error(error, 'Could not save the admission');
      }
    },
  });

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy: save.isPending, open, onClose });

  return (
    <OverlayDrawer open={open} position="end" size="medium" onOpenChange={guard.onOpenChange}>
      <form
        onSubmit={form.handleSubmit((values) => {
          if (waits && !values.changeReason) {
            form.setError('changeReason', {
              message: 'Say why the stay is no longer medico-legal: someone who keeps the MLC register reads it.',
            });
            return;
          }
          if (!save.isPending) {
            save.mutate(values);
          }
        })}
        noValidate
        style={{ display: 'contents' }}
      >
        <DrawerHeader>
          <DrawerHeaderTitle
            action={
              <Button appearance="subtle" icon={<DismissRegular />} aria-label="Close" onClick={guard.requestClose} />
            }
          >
            Edit admission {admission.admissionNumber}
          </DrawerHeaderTitle>
          <Caption1 style={{ color: tokens.colorNeutralForeground3 }}>
            The payer cannot be changed here; the insurance desk changes it in Billing.
          </Caption1>
        </DrawerHeader>
        <DrawerBody>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 12, paddingBottom: 12 }}>
            <FormGrid columns={2} minColumnWidth={200}>
              <SelectField
                control={form.control}
                name="departmentId"
                label="Department"
                placeholder="Not set"
                options={toOptions(departments.data)}
              />
              <SelectField
                control={form.control}
                name="consultantPractitionerId"
                label="Consultant in charge"
                required
                placeholder="Choose consultant"
                options={toOptions(practitioners.data)}
              />
            </FormGrid>
            <TextAreaField
              control={form.control}
              name="provisionalDiagnosis"
              label="Provisional diagnosis"
              rows={2}
              maxLength={500}
            />
            <DateField
              control={form.control}
              name="expectedDischargeDate"
              label="Expected discharge date"
              min={todayIso()}
            />
            <TextField
              control={form.control}
              name="policyNumber"
              label="New policy / TPA card number"
              hint={
                admission.policyNumberMasked
                  ? `On file: ${admission.policyNumberMasked}. Leave blank to keep it.`
                  : 'Leave blank if there is none.'
              }
              maxLength={64}
              autoComplete="off"
            />
            {admission.policyNumberMasked && (
              <SwitchField control={form.control} name="removePolicy" label="Remove the policy number on file" />
            )}
            {admission.pendingMlc && (
              <PendingGrantNotice
                approvalId={admission.pendingMlc.approvalId}
                what={admission.pendingMlc.summary}
                requestedBy={admission.pendingMlc.requestedBy}
                requestedAt={admission.pendingMlc.requestedAt}
                decides="Someone who keeps the MLC register decides it; until then the stay stays medico-legal, and free treatment under BNSS s.397 stays."
              />
            )}
            <SwitchField control={form.control} name="isMlc" label="Medico-legal case (MLC)" />
            {isMlc && <TextField control={form.control} name="mlcNumber" label="MLC number" required maxLength={64} />}
            {waits && (
              <>
                <Caption1>
                  Clearing the MLC flag or changing its number unlinks the stay from the MLC register (and ends free
                  treatment under BNSS s.397 for a victim), so someone who keeps the register approves it first. The
                  stay stays medico-legal until then.
                </Caption1>
                <TextAreaField
                  control={form.control}
                  name="changeReason"
                  label="Why the stay is no longer medico-legal"
                  required
                  rows={2}
                  maxLength={500}
                />
              </>
            )}
            <FormGrid columns={3} minColumnWidth={160}>
              <TextField control={form.control} name="attendantName" label="Attendant name" maxLength={200} />
              <TextField control={form.control} name="attendantRelation" label="Relation" maxLength={64} />
              <TextField
                control={form.control}
                name="attendantPhone"
                label="Attendant mobile"
                type="tel"
                maxLength={14}
              />
              <AttendantAadhaarFields control={form.control} onFile={admission.attendantAadhaarLast4} />
            </FormGrid>
            {dropsAadhaar && (
              <Caption1>
                Changing the attendant&apos;s name takes the Aadhaar number ending {admission.attendantAadhaarLast4} off
                the stay. If it is still theirs, enter it again.
              </Caption1>
            )}
            {admission.attendantAadhaarLast4 && (
              <SwitchField
                control={form.control}
                name="removeAttendantAadhaar"
                label="Remove the attendant's Aadhaar number"
              />
            )}
            <TextAreaField control={form.control} name="notes" label="Notes" rows={3} maxLength={1000} />
          </div>
        </DrawerBody>
        <DrawerFooter>
          <Button
            type="submit"
            appearance="primary"
            disabled={save.isPending}
            // Keeps focus while saving (a disabled button drops it); Enter can still submit, which is ignored.
            disabledFocusable={save.isPending}
            icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
          >
            {waits ? 'Ask for approval' : 'Save'}
          </Button>
          <Button onClick={guard.requestClose}>Cancel</Button>
        </DrawerFooter>
      </form>
      {guard.dialogs}
    </OverlayDrawer>
  );
}
