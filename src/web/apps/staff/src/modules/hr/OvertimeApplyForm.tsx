import { Button, makeStyles, MessageBar, MessageBarBody, Spinner, Text, tokens } from '@fluentui/react-components';
import { SendRegular } from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import { todayIso } from '@hc360/core';
import {
  applyServerErrors,
  ChoiceField,
  DateField,
  FormGrid,
  SelectField,
  TextAreaField,
  TextField,
  useNotify,
  useUnsavedChanges,
} from '@hc360/ui';
import { useState, type ReactNode } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { z } from 'zod';
import type { RaiseOvertimeRequest } from './api';
import {
  OVERTIME_CATEGORIES,
  OVERTIME_LOCATIONS,
  overtimeCategoryLabel,
  overtimeLocationLabel,
  type OvertimeCategory,
} from './labels';
import {
  endsNextDay,
  MAX_PLACE,
  MAX_REASON,
  overtimeRequestOf,
  overtimeSpanMinutes,
  validateOvertime,
  type OvertimeFormValues,
} from './overtime';
import { formatMinutes } from './shared/dates';

const schema = z
  .object({
    workDate: z.string(),
    startTime: z.string(),
    endTime: z.string(),
    category: z.string(),
    location: z.enum(OVERTIME_LOCATIONS),
    place: z.string(),
    reason: z.string(),
  })
  .superRefine((v, ctx) => {
    const problems = validateOvertime(v as OvertimeFormValues, todayIso());
    for (const [path, message] of Object.entries(problems)) {
      ctx.addIssue({ code: 'custom', path: [path], message });
    }
  });

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '14px' },
  info: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground3,
  },
  actions: { display: 'flex', gap: '8px', justifyContent: 'flex-end', flexWrap: 'wrap' },
});

/**
 * Application for overtime: the day, the start and end (an end earlier than the start is the next morning), what it is for,
 * on the premises or away, the place and the reason. It shows the hours it comes to before sending, and reminds the person to
 * press OT-In and OT-Out on the reader: the reader, not the application, is what proves the work. Used by staff for
 * themselves and by HR on an employee's behalf.
 */
export function OvertimeApplyForm({
  submit,
  submitLabel = 'Send for approval',
  onCancel,
  header,
}: {
  /** Sends the application; reject to show the error on the form. */
  submit: (request: RaiseOvertimeRequest) => Promise<unknown>;
  submitLabel?: string;
  onCancel?: () => void;
  header?: ReactNode;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const [busy, setBusy] = useState(false);
  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: {
      workDate: todayIso(),
      startTime: '',
      endTime: '',
      category: '',
      location: 'OnPremises',
      place: '',
      reason: '',
    },
  });
  const [startTime, endTime, location] = useWatch({
    control: form.control,
    name: ['startTime', 'endTime', 'location'],
  });
  const minutes = overtimeSpanMinutes(startTime, endTime);
  const away = location === 'OffPremises';

  const onValid = async (values: z.infer<typeof schema>) => {
    setBusy(true);
    try {
      await submit(overtimeRequestOf(values as OvertimeFormValues));
    } catch (error) {
      if (!applyServerErrors(error, form.setError)) {
        notify.error(error, 'Could not apply for overtime');
      }
    } finally {
      setBusy(false);
    }
  };

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy, onClose: onCancel ?? noop });

  return (
    <form onSubmit={form.handleSubmit(onValid)} noValidate className={styles.form}>
      {header}
      <MessageBar intent="info">
        <MessageBarBody>
          Press <strong>OT-In</strong> on the attendance reader when the overtime starts and <strong>OT-Out</strong>{' '}
          when it ends. For overtime away from the hospital, press OT-In as you leave and OT-Out when you are back; if
          you go home from there, ask for a missed-punch correction with the time you finished. Only the time the reader
          shows is paid, up to what is approved.
        </MessageBarBody>
      </MessageBar>
      <FormGrid columns={3} minColumnWidth={160}>
        <DateField control={form.control} name="workDate" label="Day the overtime starts" required />
        <TextField control={form.control} name="startTime" label="Start time" type="time" required />
        <TextField control={form.control} name="endTime" label="End time" type="time" required />
      </FormGrid>
      <div className={styles.info} role="status">
        {minutes === null ? (
          <Text>Enter the start and end times to see the hours.</Text>
        ) : (
          <>
            <Text weight="semibold">{formatMinutes(minutes)} of overtime</Text>
            {endsNextDay(startTime, endTime) && (
              <Text>The end time is earlier than the start time, so it ends the next morning.</Text>
            )}
          </>
        )}
      </div>
      <FormGrid columns={2} minColumnWidth={200}>
        <SelectField
          control={form.control}
          name="category"
          label="What the overtime is for"
          required
          placeholder="Choose"
          options={OVERTIME_CATEGORIES.map((c: OvertimeCategory) => ({ value: c, label: overtimeCategoryLabel[c] }))}
        />
        <ChoiceField
          control={form.control}
          name="location"
          label="Where"
          options={OVERTIME_LOCATIONS.map((l) => ({ value: l, label: overtimeLocationLabel[l] }))}
        />
      </FormGrid>
      <TextField
        control={form.control}
        name="place"
        label="Place"
        required={away}
        maxLength={MAX_PLACE}
        hint={
          away
            ? 'For example the camp site or the hospital the patient is taken to.'
            : 'Only for overtime away from the hospital.'
        }
        disabled={!away}
      />
      <TextAreaField
        control={form.control}
        name="reason"
        label="Reason"
        required
        rows={3}
        maxLength={MAX_REASON}
        hint="At least 10 characters."
      />
      <div className={styles.actions}>
        {onCancel && (
          <Button onClick={guard.requestClose} disabled={busy}>
            Cancel
          </Button>
        )}
        <Button
          type="submit"
          appearance="primary"
          disabled={busy}
          icon={busy ? <Spinner size="tiny" aria-hidden /> : <SendRegular />}
        >
          {submitLabel}
        </Button>
      </div>
      {guard.dialogs}
    </form>
  );
}

function noop() {}
