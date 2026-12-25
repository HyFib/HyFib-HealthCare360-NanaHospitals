import { queryOptions } from '@tanstack/react-query';
import { z } from 'zod';
import { api } from '@/lib/api';
import { isValidGstin } from '@/modules/inventory/gst';

// The pharmacy's own GST registration (server `GstRegistrationEndpoints`): from its start date the pharmacy's invoices are
// issued under this GSTIN instead of the hospital's.

export interface PharmacyGstRegistration {
  gstin?: string | null;
  legalName?: string | null;
  tradeName?: string | null;
  /** The first day (yyyy-MM-dd, India) the pharmacy sells under its own GSTIN. */
  effectiveFrom?: string | null;
  /** The version of what is saved; absent while nothing is. Sent back with a change (REL-04). */
  version?: number;
}

export interface PharmacyGstRegistrationView {
  registration: PharmacyGstRegistration;
  /** Its invoices are already issued under it: the GSTIN and the start date can no longer change. */
  inForce: boolean;
}

const PATH = '/api/v1/pharmacy/gst-registration';

export const gstRegistrationKey = ['pharmacy', 'gst-registration'] as const;

export const gstRegistrationQuery = () =>
  queryOptions({
    queryKey: gstRegistrationKey,
    queryFn: ({ signal }) => api.get<PharmacyGstRegistrationView>(PATH, { signal }),
  });

export const gstRegistrationApi = {
  save: (registration: PharmacyGstRegistration) => api.put<void>(PATH, registration),
};

export const MAX_NAME = 100;

/**
 * The form's rules, as the server's `PharmacyGstRules`: all of it or nothing (nothing keeps the pharmacy under the
 * hospital's GSTIN, and is refused once its own is in use), and no start date in the past unless it is the saved one.
 */
export function gstRegistrationSchema(view: PharmacyGstRegistrationView, today: string) {
  return z
    .object({
      gstin: z.string().trim(),
      legalName: z.string().trim().max(MAX_NAME, `Use at most ${MAX_NAME} characters.`),
      tradeName: z.string().trim().max(MAX_NAME, `Use at most ${MAX_NAME} characters.`),
      effectiveFrom: z.string().nullable(),
    })
    .superRefine((v, ctx) => {
      const problem = (path: keyof typeof v, message: string) =>
        ctx.addIssue({ code: 'custom', path: [path], message });
      if (!view.inForce && !v.gstin && !v.legalName && !v.tradeName && !v.effectiveFrom) {
        return;
      }
      if (!v.gstin) {
        problem('gstin', "Enter the pharmacy's GSTIN.");
      } else if (!isValidGstin(v.gstin)) {
        problem('gstin', 'This GSTIN does not check: look at it again on the registration certificate.');
      }
      if (!v.legalName) {
        problem('legalName', "Enter the legal name the pharmacy's registration is in.");
      }
      if (!v.effectiveFrom) {
        problem('effectiveFrom', 'Enter the first day the pharmacy sells under its own GSTIN.');
      } else if (v.effectiveFrom < today && v.effectiveFrom !== view.registration.effectiveFrom) {
        problem('effectiveFrom', 'Choose today or a later day.');
      }
    });
}

export type GstRegistrationForm = z.infer<ReturnType<typeof gstRegistrationSchema>>;

export function toGstRegistrationForm(registration: PharmacyGstRegistration): GstRegistrationForm {
  return {
    gstin: registration.gstin ?? '',
    legalName: registration.legalName ?? '',
    tradeName: registration.tradeName ?? '',
    effectiveFrom: registration.effectiveFrom ?? null,
  };
}

export function toGstRegistration(form: GstRegistrationForm): PharmacyGstRegistration {
  return {
    gstin: form.gstin.replace(/\s/g, '').toUpperCase() || null,
    legalName: form.legalName.trim() || null,
    tradeName: form.tradeName.trim() || null,
    effectiveFrom: form.effectiveFrom || null,
  };
}
