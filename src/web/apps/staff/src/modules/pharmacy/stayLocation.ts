import { useQueryClient } from '@tanstack/react-query';
import { usePermission } from '@/lib/permissions';
import { inpatientQueries } from '@/modules/inpatient/api';
import { ADMITTED_READERS } from '@/modules/inpatient/permissions';

/** A ward and a bed, as a stay or a ward indent names them. */
export interface WardLocation {
  wardName: string | null;
  bedLabel: string | null;
}

/** "Surgical ward / SW-12", or null when neither is known. */
export function locationText(location: WardLocation | null | undefined): string | null {
  const text = [location?.wardName?.trim(), location?.bedLabel?.trim()].filter(Boolean).join(' / ');
  return text || null;
}

export interface WardDestination {
  /** Where the medicines go. */
  location: WardLocation;
  /** Read from the stay at issue time; false when only the indent's own words were there to go by. */
  fromStay: boolean;
  /** The stay's ward or bed is not the one the indent names: the patient moved after the ward raised it. */
  moved: boolean;
}

const named = (value: string | null | undefined) => (value ?? '').trim().toLowerCase();

/**
 * Where an indent's medicines go (review finding PH-4): the stay's ward and bed at issue time, as the admission has them,
 * because the patient may have moved to another bed after the ward raised the indent; the indent's own ward and bed only
 * when the stay cannot be read (the user may not read admissions, or it did not answer). The indent says it moved when a
 * ward or a bed it names is not the stay's.
 */
export function wardDestination(indent: WardLocation, stay: WardLocation | null | undefined): WardDestination {
  if (!stay || locationText(stay) === null) {
    return { location: indent, fromStay: false, moved: false };
  }
  const differs = (given: string | null, now: string | null) => named(given) !== '' && named(given) !== named(now);
  return {
    location: stay,
    fromStay: true,
    moved: differs(indent.wardName, stay.wardName) || differs(indent.bedLabel, stay.bedLabel),
  };
}

/**
 * Reads the ward and bed of the stay `admissionId` as they are now, at issue time, for a user who may look up the admitted
 * patients (the IP pharmacist does); null when they may not, or the read fails.
 */
export function useStayReader(admissionId: string): () => Promise<WardLocation | null> {
  const queryClient = useQueryClient();
  const canRead = usePermission(ADMITTED_READERS);
  return async () => {
    if (!canRead) {
      return null;
    }
    try {
      const admission = await queryClient.fetchQuery({ ...inpatientQueries.admission(admissionId), staleTime: 0 });
      return { wardName: admission.wardName, bedLabel: admission.bedLabel };
    } catch {
      return null;
    }
  };
}
