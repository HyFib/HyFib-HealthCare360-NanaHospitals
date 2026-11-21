import { isApiError, type ApiError } from '@hc360/core';

/**
 * The server's refusal (422) of a refill, or of recording refills, in the name of a doctor whose medical council registration
 * has lapsed as HR records it. It goes ahead only with a clinical reason, which is audited.
 */
export const REFILL_REGISTRATION_LAPSED = 'refill.prescriber_registration_lapsed';

/** The fewest characters, once trimmed, the clinical reason for going ahead may have. */
export const OVERRIDE_REASON_MINIMUM = 10;

/** The longest the clinical reason may be (the server keeps up to 1000 characters). */
export const OVERRIDE_REASON_MAXIMUM = 1000;

export const isRegistrationLapsed = (error: unknown): error is ApiError =>
  isApiError(error) && error.code === REFILL_REGISTRATION_LAPSED;
