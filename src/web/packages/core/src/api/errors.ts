/** The server logs every request under this id and sends it back (CorrelationIdMiddleware, SRS OBS-04). */
export const CORRELATION_HEADER = 'X-Correlation-Id';

/**
 * The language the user chose in the app (`en`, `hi`). The server writes its text for patients (refusals, the PDFs) in
 * it, ahead of the preference on the patient's record (RequestLanguageMiddleware, SRS PP-06).
 */
export const LANGUAGE_HEADER = 'X-HC360-Language';

/** RFC 9457 Problem Details as produced by the HC360 server. */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
  data?: unknown;
  traceId?: string;
  referenceId?: string;
}

/** Error thrown by the API client. `status` 0 means the server could not be reached (WiFi/network). */
export class ApiError extends Error {
  readonly status: number;
  readonly title: string;
  readonly detail?: string;
  readonly code?: string;
  readonly fieldErrors: Record<string, string[]>;
  readonly data?: unknown;
  readonly referenceId?: string;

  constructor(problem: ProblemDetails & { status: number }) {
    super(problem.detail ?? problem.title ?? 'Request failed');
    this.name = 'ApiError';
    this.status = problem.status;
    this.title = problem.title ?? 'Request failed';
    this.detail = problem.detail;
    this.code = problem.code;
    this.fieldErrors = problem.errors ?? {};
    this.data = problem.data;
    this.referenceId = problem.referenceId ?? problem.traceId;
  }

  get isNetworkError(): boolean {
    return this.status === 0;
  }

  get isValidation(): boolean {
    return this.status === 400 && Object.keys(this.fieldErrors).length > 0;
  }

  get isConflict(): boolean {
    return this.status === 409;
  }

  get isForbidden(): boolean {
    return this.status === 403;
  }

  /** The best single sentence to show a user. */
  get userMessage(): string {
    if (this.isValidation) {
      return Object.values(this.fieldErrors)[0]?.[0] ?? this.title;
    }
    return this.detail ?? this.title;
  }
}

export async function toApiError(response: Response): Promise<ApiError> {
  let problem: ProblemDetails = {};
  try {
    if ((response.headers.get('content-type') ?? '').includes('json')) {
      problem = (await response.json()) as ProblemDetails;
    }
  } catch {
    // Body was not JSON — fall back to a status-based title.
  }

  // The id the server logged the request under, for support, when the body does not carry one of its own.
  const referenceId = problem.referenceId ?? problem.traceId ?? response.headers.get(CORRELATION_HEADER) ?? undefined;
  return new ApiError({
    ...problem,
    referenceId,
    status: response.status,
    title: problem.title ?? defaultTitle(response.status),
  });
}

function defaultTitle(status: number): string {
  switch (status) {
    case 401:
      return 'Please sign in again';
    case 403:
      return 'You do not have permission for this action';
    case 404:
      return 'Not found';
    case 409:
      return 'This record was changed elsewhere';
    case 429:
      return 'Too many requests — please wait a moment';
    default:
      return status >= 500 ? 'The server had a problem' : 'Request failed';
  }
}

export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError;
}

/** The problem code of an answer refused because an administrator switched the feature off. */
export const FEATURE_DISABLED = 'feature.disabled';

/** The problem code of an answer refused because the session's screen is locked (423): it waits for the PIN. */
export const SESSION_LOCKED = 'auth.session_locked';

export function isSessionLocked(error: unknown): error is ApiError {
  return isApiError(error) && error.status === 423 && error.code === SESSION_LOCKED;
}

/**
 * The code of a save the server refused because saving is paused (strict replication's standby mode, SRS DED-20): the
 * standby server does not confirm saves, so nothing was saved, and saving it again once the banner goes is safe.
 */
export const SAVING_PAUSED = 'saving.paused';

export function isSavingPaused(error: unknown): error is ApiError {
  return isApiError(error) && error.status === 503 && error.code === SAVING_PAUSED;
}

/** The feature a `feature.disabled` answer names ("telehealth", "patientPortal"). */
export function featureOf(error: unknown): string | undefined {
  if (!isApiError(error) || error.code !== FEATURE_DISABLED) {
    return undefined;
  }
  const data = error.data as { feature?: unknown } | null | undefined;
  return typeof data?.feature === 'string' ? data.feature : undefined;
}

/**
 * True for an answer refused because the feature is switched off (Hospital setup > Features): 503 when the whole
 * screen is off, 422 when only one option is (a video appointment, say). With `feature`, only for that feature.
 */
export function isFeatureDisabled(error: unknown, feature?: string): error is ApiError {
  return isApiError(error) && error.code === FEATURE_DISABLED && (!feature || featureOf(error) === feature);
}
