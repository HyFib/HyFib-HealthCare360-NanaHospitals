import type { z } from 'zod';
import { AADHAAR_CONSENT_NEEDED, AADHAAR_INVALID } from '@/modules/patients/aadhaar';
import { isValidAadhaar } from '@/modules/patients/validation';

/** The attendant's Aadhaar number on the admission forms (admit, edit). */
export interface AttendantAadhaarValues {
  attendantName: string;
  attendantAadhaarNumber: string;
  attendantAadhaarConsent: boolean;
}

/** What is wrong with the attendant's Aadhaar number, as the server finds it: nothing when none is given. */
export function attendantAadhaarIssues(values: AttendantAadhaarValues, ctx: z.RefinementCtx): void {
  if (!values.attendantAadhaarNumber) {
    return;
  }
  if (!isValidAadhaar(values.attendantAadhaarNumber)) {
    ctx.addIssue({ code: 'custom', path: ['attendantAadhaarNumber'], message: AADHAAR_INVALID });
  }
  if (!values.attendantName) {
    ctx.addIssue({
      code: 'custom',
      path: ['attendantName'],
      message: 'Enter the name of the attendant whose Aadhaar number this is.',
    });
  }
  if (!values.attendantAadhaarConsent) {
    ctx.addIssue({ code: 'custom', path: ['attendantAadhaarConsent'], message: AADHAAR_CONSENT_NEEDED });
  }
}
