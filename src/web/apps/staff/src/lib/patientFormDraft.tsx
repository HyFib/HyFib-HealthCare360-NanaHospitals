import { draftStorage, draftStorageKey, useSession } from '@hc360/core';
import { useCallback, type ReactNode } from 'react';
import { useWatch, type FieldValues, type Path, type UseFormReturn } from 'react-hook-form';
import { PatientDraftOffer, type DescribeDraft } from './PatientDraftOffer';

export type { DescribeDraft } from './PatientDraftOffer';

/** The key a form's draft is kept under: the form's, for the patient chosen on it, or for none chosen yet. */
export function patientDraftKey(form: string, patientId: string | null | undefined): string {
  return `${form}:${patientId ?? 'no-patient'}`;
}

/**
 * The draft of a form about one patient (admitting, a lab order, a surgery booking; SRS DED-10). It is kept under the
 * patient chosen on the form, and offered again only on that patient's form, or, for one typed before a patient was
 * chosen, on a form with none chosen yet (review W-4). One draft for every patient let "Restore it" put the patient of an
 * unfinished form on another patient's form, without a word. Render `offer` where the restore bar goes (it also keeps
 * the draft while the form is open), and `clear` once the form is saved. The form's patient is its `patient` field.
 */
export function usePatientFormDraft<T extends FieldValues>(
  form: UseFormReturn<T>,
  name: string,
  describe: DescribeDraft,
): { offer: ReactNode; clear: () => void } {
  const patient = useWatch({ control: form.control, name: 'patient' as Path<T> }) as unknown as { id: string } | null;
  const patientId = patient?.id ?? null;
  const key = patientDraftKey(name, patientId);
  const userId = useSession((s) => s.user?.id);
  const clear = useCallback(() => {
    if (userId) {
      draftStorage.removeItem(draftStorageKey(userId, key));
    }
  }, [userId, key]);
  return {
    // Mounted again for each patient chosen: it reads that patient's draft, and keeps the form's under that patient.
    offer: <PatientDraftOffer key={key} form={form} draftKey={key} patientId={patientId} describe={describe} />,
    clear,
  };
}
