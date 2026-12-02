import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from './client';
import { ApiError } from './errors';
import { forgetRememberedKeys } from './rememberedKeys';

/**
 * A write whose outcome is not known, refused next because the session is over (review W-8). A 401 comes from
 * authentication, ahead of the server's idempotency store, so it says nothing about the first attempt: the key kept for
 * it stays, and the same write, made again once the user has signed in again (from its draft), still carries it, so the
 * server answers with the first attempt's outcome instead of saving it twice.
 */
describe('a write whose outcome is not known, when the session turns out to be over', () => {
  const receipt = { billId: 'b1', amount: 500, mode: 'Cash' };
  let keys: (string | null)[];

  beforeEach(() => {
    forgetRememberedKeys();
    keys = [];
    // The client's waits (backoff) pass at once.
    vi.spyOn(globalThis, 'setTimeout').mockImplementation(((callback: () => void) => {
      callback();
      return 0;
    }) as unknown as typeof setTimeout);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  function server(...answers: (() => Response | Promise<Response>)[]) {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (_url: string, init: RequestInit) => {
        keys.push(new Headers(init.headers).get('Idempotency-Key'));
        const next = answers.shift();
        if (!next) {
          throw new Error('No answer left for this call.');
        }
        return next();
      }),
    );
  }

  const unreachable = () => Promise.reject(new TypeError('Failed to fetch'));
  const sessionOver = () =>
    new Response(JSON.stringify({ title: 'Unauthorized', status: 401, code: 'auth.session_ended' }), {
      status: 401,
      headers: { 'content-type': 'application/problem+json' },
    });
  const saved = () =>
    new Response(JSON.stringify({ receiptNo: 'NHR-1' }), {
      status: 201,
      headers: { 'content-type': 'application/json' },
    });

  function client(refreshAccessToken: () => Promise<string | null>) {
    return createApiClient({
      clientType: 'web',
      getAccessToken: () => 'token-1',
      refreshAccessToken,
      onSessionExpired: vi.fn(),
      getUserId: () => 'u-asha',
    });
  }

  it('keeps its key when the token cannot be renewed', async () => {
    server(unreachable, unreachable, unreachable, sessionOver, saved);
    const api = client(async () => null);

    await expect(api.post('/api/v1/billing/receipts', receipt)).rejects.toBeInstanceOf(ApiError);
    await expect(api.post('/api/v1/billing/receipts', receipt)).rejects.toMatchObject({ status: 401 });
    await api.post('/api/v1/billing/receipts', receipt);

    expect(new Set(keys).size).toBe(1);
  });

  it('keeps its key when the renewed token is refused too', async () => {
    server(unreachable, unreachable, unreachable, sessionOver, sessionOver, saved);
    const api = client(async () => 'token-2');

    await expect(api.post('/api/v1/billing/receipts', receipt)).rejects.toBeInstanceOf(ApiError);
    await expect(api.post('/api/v1/billing/receipts', receipt)).rejects.toMatchObject({ status: 401 });
    await api.post('/api/v1/billing/receipts', receipt);

    expect(new Set(keys).size).toBe(1);
  });
});
