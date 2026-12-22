import { CORRELATION_HEADER } from '@hc360/core';

/*
 * The sign-in in front of this address. The hospital publishes the dashboard through a tunnel, behind a sign-in of the
 * tunnel's own (Cloudflare Access; DEPLOYMENT.md, "The executive dashboard from outside the hospital"). That sign-in runs
 * out by itself, a day after it was made unless the hospital chose otherwise, while the page may stay open for longer.
 * From then on it answers the page's requests in HC360's place, and only opening the page again gets to its sign-in.
 */

const listeners = new Set<() => void>();

/** Calls `listener` when the sign-in in front of this address turned a request away. Answers the unsubscribe. */
export function onGatewayRefusal(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/**
 * The browser's `fetch`, for every request of the page. An answer of the sign-in in front is told to `onGatewayRefusal`
 * and fails the request as one that never reached HC360, which it did not: so a sign-out it stopped is kept, and sent
 * once HC360 can be reached again, rather than taken for done.
 */
export const gatewayFetch: typeof fetch = async (input, init) => {
  const headers = new Headers(init?.headers);
  // Asks Cloudflare Access to answer 401 rather than to send the request on to its sign-in page, on another site.
  headers.set('X-Requested-With', 'XMLHttpRequest');
  const response = await fetch(input, { ...init, headers, redirect: 'manual' });
  if (isGatewayRefusal(response)) {
    listeners.forEach((listener) => listener());
    throw new TypeError('The sign-in in front of this address answered in place of HC360.');
  }
  return response;
};

/**
 * Whether the sign-in in front answered: HC360 redirects no request of the page's, and puts its correlation id on every
 * answer (CorrelationIdMiddleware), a refusal too.
 */
function isGatewayRefusal(response: Response): boolean {
  return (
    response.type === 'opaqueredirect' ||
    ((response.status === 401 || response.status === 403) &&
      !response.headers.has(CORRELATION_HEADER) &&
      !(response.headers.get('content-type') ?? '').includes('application/problem+json'))
  );
}
