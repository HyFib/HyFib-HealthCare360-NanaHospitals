import { Button, Caption1, makeStyles, MessageBar, MessageBarBody, Spinner, tokens } from '@fluentui/react-components';
import { SaveRegular } from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import { formatDate, isApiError, todayIso } from '@hc360/core';
import {
  applyServerErrors,
  ConfirmDialog,
  DateField,
  FormGrid,
  Section,
  TextField,
  useLeaveGuard,
  useNotify,
} from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import {
  gstRegistrationApi,
  gstRegistrationKey,
  gstRegistrationSchema,
  MAX_NAME,
  toGstRegistration,
  toGstRegistrationForm,
  type GstRegistrationForm as Values,
  type PharmacyGstRegistrationView,
} from './gstRegistration';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '16px' },
  footer: { display: 'flex', justifyContent: 'flex-end', gap: '12px', alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** What the registration does today, in a sentence. */
function status({ registration, inForce }: PharmacyGstRegistrationView): string {
  if (inForce) {
    return `The pharmacy has sold under its own GSTIN since ${formatDate(registration.effectiveFrom)}. Its GSTIN and that day cannot change, because invoices were issued under them; the names can be corrected.`;
  }
  return registration.gstin && registration.effectiveFrom
    ? `The pharmacy sells under the hospital's GSTIN until ${formatDate(registration.effectiveFrom)}, then under its own. Until that day you can change this, or empty every field to cancel it.`
    : "Not set: the pharmacy sells under the hospital's GSTIN. Nothing changes until the GSTIN, the legal name and the start date are saved.";
}

/** The pharmacy's GSTIN, names and start date; mounted again whenever they are read, so it is filled from `view`. */
export function GstRegistrationForm({ view }: { view: PharmacyGstRegistrationView }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const today = todayIso();
  const form = useForm<Values>({
    resolver: zodResolver(gstRegistrationSchema(view, today)),
    defaultValues: toGstRegistrationForm(view.registration),
  });
  const { control, formState } = form;
  // Asked first when saving puts the registration in use at once: that cannot be taken back.
  const [asking, setAsking] = useState<Values | null>(null);
  const [refused, setRefused] = useState<string | null>(null);

  const save = useMutation({
    mutationFn: (values: Values) =>
      gstRegistrationApi.save({ ...toGstRegistration(values), version: view.registration.version }),
    onSuccess: (_, values) => {
      form.reset(values);
      notify.success('GST registration saved');
      void queryClient.invalidateQueries({ queryKey: gstRegistrationKey });
    },
    onError: (error) => {
      if (!applyServerErrors(error, form.setError)) {
        setRefused(isApiError(error) ? error.userMessage : 'The registration was not saved. Try again.');
      }
    },
    onSettled: () => setAsking(null),
  });

  const submit = (values: Values) => {
    setRefused(null);
    if (!view.inForce && values.effectiveFrom === today) {
      setAsking(values);
    } else {
      save.mutate(values);
    }
  };

  // Leaving the screen or closing the window with unsaved changes asks first (SRS UX-08).
  useLeaveGuard({ dirty: formState.isDirty, busy: save.isPending });

  return (
    <form className={styles.form} onSubmit={form.handleSubmit(submit)} noValidate>
      <MessageBar intent={view.inForce ? 'success' : 'info'} layout="multiline">
        <MessageBarBody>{status(view)}</MessageBarBody>
      </MessageBar>
      <Section
        title="Registration"
        description="Enter these as they are on the pharmacy's GST registration certificate. They apply to this facility."
      >
        <FormGrid columns={2} minColumnWidth={220}>
          <TextField
            control={control}
            name="gstin"
            label="GSTIN"
            required
            hint="15 characters, in the hospital's state and not the hospital's own."
            maxLength={20}
            autoComplete="off"
            disabled={view.inForce}
          />
          <DateField
            control={control}
            name="effectiveFrom"
            label="Start date"
            required
            hint="The first day the pharmacy sells under its own GSTIN: today or later."
            min={view.inForce ? undefined : today}
            disabled={view.inForce}
          />
          <TextField
            control={control}
            name="legalName"
            label="Legal name"
            required
            hint="Printed on every tax invoice."
            maxLength={MAX_NAME}
            autoComplete="off"
          />
          <TextField
            control={control}
            name="tradeName"
            label="Trade name"
            hint="Only when it differs from the legal name."
            maxLength={MAX_NAME}
            autoComplete="off"
          />
        </FormGrid>
      </Section>
      {refused && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>{refused}</MessageBarBody>
        </MessageBar>
      )}
      <div className={styles.footer}>
        {!formState.isDirty && <Caption1 className={styles.muted}>No changes to save.</Caption1>}
        <Button
          type="submit"
          appearance="primary"
          icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : <SaveRegular />}
          disabled={save.isPending || !formState.isDirty}
        >
          Save
        </Button>
      </div>
      <ConfirmDialog
        open={asking !== null}
        title="Start under the pharmacy's GSTIN today?"
        confirmLabel="Start today"
        busy={save.isPending}
        onConfirm={() => asking && save.mutate(asking)}
        onCancel={() => setAsking(null)}
      >
        The pharmacy&rsquo;s next invoice is issued under {asking && toGstRegistration(asking).gstin}. From then on its
        GSTIN and start date cannot be changed or taken back.
      </ConfirmDialog>
    </form>
  );
}
