import { Button, MessageBar, MessageBarActions, MessageBarBody } from '@fluentui/react-components';
import { DocumentArrowLeftRegular } from '@fluentui/react-icons';
import { draftStorage, draftStorageKey, useDrafts, useSession } from '@hc360/core';
import { useEffect, type ReactNode } from 'react';
import type { FieldValues, UseFormReturn } from 'react-hook-form';
import { useFormDraft } from './useFormDraft';

/** The patient a form is about, as its `patient` field holds it. */
interface FormPatient {
  id: string;
}

/** What the restore bar says of a draft: when it was kept (ISO), and whether it is the patient's on the form. */
export type DescribeDraft = (savedAt: string, ofPatient: boolean) => ReactNode;

/**
 * The restore bar of a form's draft for the patient chosen on it (`usePatientFormDraft`), which also keeps the form's
 * draft under that patient while it is mounted: mount it again (a key) for each patient chosen.
 */
export function PatientDraftOffer<T extends FieldValues>({
  form,
  draftKey,
  patientId,
  describe,
}: {
  form: UseFormReturn<T>;
  draftKey: string;
  patientId: string | null;
  describe: DescribeDraft;
}) {
  const draft = useFormDraft(form, draftKey);
  const userId = useSession((s) => s.user?.id);
  const draftsOpen = useDrafts((s) => userId !== undefined && s.openFor === userId);
  // Choosing the patient was the form's last change, made before this was mounted for them, so the draft keeping above did
  // not see it: what the form holds now is kept under the patient at once, as its next change would be. Not over a draft
  // of theirs on offer, which stays until it is restored or discarded, nor before the user's drafts are open, when one
  // kept on the computer for them has not been read yet.
  useEffect(() => {
    if (!userId || !draftsOpen) {
      return;
    }
    const storageKey = draftStorageKey(userId, draftKey);
    const values = form.getValues();
    if (
      draftStorage.getItem(storageKey) === null &&
      JSON.stringify(values) !== JSON.stringify(form.formState.defaultValues ?? {})
    ) {
      draftStorage.setItem(storageKey, JSON.stringify({ value: values, savedAt: Date.now() }));
    }
  }, [form, userId, draftKey, draftsOpen]);
  const saved = draft.saved;
  // A draft of another patient's form is never offered on this one, whatever key it was kept under.
  const draftPatient = (saved?.value as { patient?: FormPatient | null } | undefined)?.patient?.id ?? null;
  if (!saved || draftPatient !== patientId) {
    return null;
  }
  return (
    <MessageBar intent="info" icon={<DocumentArrowLeftRegular />}>
      <MessageBarBody>{describe(new Date(saved.savedAt).toISOString(), patientId !== null)}</MessageBarBody>
      <MessageBarActions>
        <Button onClick={draft.restore}>Restore it</Button>
        <Button appearance="subtle" onClick={draft.discard}>
          Discard
        </Button>
      </MessageBarActions>
    </MessageBar>
  );
}
