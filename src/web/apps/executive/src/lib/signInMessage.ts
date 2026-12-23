import { isApiError } from '@hc360/core';

/** What the server answered, in words for the person signing in (its own words where it gives them). */
export function signInMessage(error: unknown): string {
  if (!isApiError(error)) {
    return 'Sign-in did not work. Please try again.';
  }
  // Not reached, or answered by the tunnel in its place: a failure of HC360's own comes with words of its own.
  if (error.isNetworkError || (error.status >= 500 && !error.detail)) {
    return "The hospital's server cannot be reached. Check your internet connection and try again.";
  }
  if (error.status === 429 && !error.detail) {
    return 'Too many attempts. Wait a few minutes before you try again.';
  }
  // Refused by HC360 without a word: the request did not carry the token of the sign-in in front of this address.
  if (error.status === 403 && !error.code) {
    return 'This address refused the sign-in. Open the dashboard from the link the hospital gave you, and sign in to it again.';
  }
  return error.userMessage;
}
