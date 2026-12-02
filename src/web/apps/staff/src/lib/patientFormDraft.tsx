import { draftStorage, draftStorageKey, useSession } from '@hc360/core';
import { useCallback, useEffect, type ReactNode } from 'react';
import { useWatch, type FieldValues, type Path, type UseFormReturn } from 'react-hook-form';
import { PatientDraftOffer, type DescribeDraft } from './PatientDraftOffer';

export type { DescribeDraft } from './PatientDraftOffer';

/**
 * The key a form's draft is kept under: the form's, for the patient chosen on it (by a hash of the patient's id), or for
 * none chosen yet. The drafts kept on the computer are encrypted, but their keys are not, and a key naming the patient
 * would say on the computer which patients a user had unsaved forms for.
 */
export function patientDraftKey(form: string, patientId: string | null | undefined): string {
  return `${form}:${patientId ? hashed(patientId) : 'no-patient'}`;
}

/**
 * The draft of a form about one patient (admitting, a lab order, a surgery booking; SRS DED-10). It is kept under the
 * patient chosen on the form, and offered again only on that patient's form, or, for one typed before a patient was
 * chosen, on a form with none chosen yet (review W-4). One draft for every patient let "Restore it" put the patient of an
 * unfinished form on another patient's form, without a word. What was typed before the patient was chosen goes with
 * that patient once they are: it is kept under them, and nothing of it stays to be offered on the next form, another
 * patient's perhaps. Render `offer` where the restore bar goes (it also keeps the draft while the form is open), and
 * `clear` once the form is saved. The form's patient is its `patient` field. Drafts an older HC360 kept under the form's
 * key alone, for any patient, are no longer offered; they go when their user signs out.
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

  // A patient was chosen: what was typed before is the form's draft for them now (the offer keeps it under them as it
  // mounts for them, before this runs), and no longer one for a form with no patient chosen (review W-4).
  useEffect(() => {
    if (userId && patientId) {
      draftStorage.removeItem(draftStorageKey(userId, patientDraftKey(name, null)));
    }
  }, [userId, patientId, name]);

  const clear = useCallback(() => {
    if (userId) {
      draftStorage.removeItem(draftStorageKey(userId, key));
      draftStorage.removeItem(draftStorageKey(userId, patientDraftKey(name, null)));
    }
  }, [userId, key, name]);
  return {
    // Mounted again for each patient chosen: it reads that patient's draft, and keeps the form's under that patient.
    offer: <PatientDraftOffer key={key} form={form} draftKey={key} patientId={patientId} describe={describe} />,
    clear,
  };
}

/**
 * A patient's id as a draft's key holds it: hashed (53 bits, cyrb53), so the key does not name the patient. Two
 * patients' drafts of one form sharing a key is far too unlikely to matter, and a draft is offered only on the form of the
 * patient it holds anyway (`PatientDraftOffer`).
 */
function hashed(id: string): string {
  let h1 = 0xdeadbeef;
  let h2 = 0x41c6ce57;
  for (let i = 0; i < id.length; i++) {
    const code = id.charCodeAt(i);
    h1 = Math.imul(h1 ^ code, 2654435761);
    h2 = Math.imul(h2 ^ code, 1597334677);
  }
  h1 = Math.imul(h1 ^ (h1 >>> 16), 2246822507) ^ Math.imul(h2 ^ (h2 >>> 13), 3266489909);
  h2 = Math.imul(h2 ^ (h2 >>> 16), 2246822507) ^ Math.imul(h1 ^ (h1 >>> 13), 3266489909);
  return (4294967296 * (2097151 & h2) + (h1 >>> 0)).toString(36);
}
