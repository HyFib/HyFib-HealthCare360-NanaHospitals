import type * as Core from '@hc360/core';
import { useSession } from '@hc360/core';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { act, render, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createFakeFetch, FACILITY_ID, paged, STAFF_USER } from '@/test/fakeApi';
import { useLiveOrders } from './hooks';
import { orderQueries } from './ordersApi';

// A doctor's EMR with a patient's orders open is live: when the facility's topic tells of an order of the patient placed
// or changed (a department started a line, completed it, or withdrew it as the visit closed), the orders panel reads the
// list again, under the key it is cached by. What is told of another patient, of another facility, or of anything else
// leaves the list as it is. The server's events are replaced: a test pushes them as the server would.

const live = vi.hoisted(() => {
  type Listener = (envelope: { topic: string; name: string; payload: unknown; at: string }) => void;
  const listeners = new Set<Listener>();
  return {
    listen(listener: Listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    push(topic: string, name: string, payload: unknown) {
      for (const listener of [...listeners]) {
        listener({ topic, name, payload, at: new Date().toISOString() });
      }
    },
  };
});

vi.mock('@hc360/core', async (importOriginal) => {
  const { useEffect } = await import('react');
  return {
    ...(await importOriginal<typeof Core>()),
    useRealtimeEvent: (
      topic: string | null | undefined,
      eventName: string | null,
      handler: (payload: unknown, envelope: Core.RealtimeEnvelope) => void,
    ) => {
      useEffect(
        () =>
          topic
            ? live.listen((envelope) => {
                if (envelope.topic === topic && (!eventName || envelope.name === eventName)) {
                  handler(envelope.payload, envelope);
                }
              })
            : undefined,
        [topic, eventName, handler],
      );
    },
  };
});

const PATIENT_ID = '0192a000-0000-7000-8000-0000000001a1';
const OTHER_PATIENT_ID = '0192a000-0000-7000-8000-0000000001a2';
const ORDER_ID = '0192a000-0000-7000-8000-0000000001b1';
const FACILITY = `facility:${FACILITY_ID}`;
const OTHER_FACILITY = `facility:${STAFF_USER.facilities[1]!.id}`;

/** The orders panel's list of the patient's orders, kept live as the panel keeps it. */
function OrdersList({ patientId }: { patientId: string }) {
  useQuery(orderQueries.list(patientId));
  useLiveOrders(patientId);
  return null;
}

let server: ReturnType<typeof createFakeFetch>;

/** How many times the list of the patient's orders was read from the server. */
function reads() {
  return server.requests.filter(
    (r) => r.path === '/api/v1/clinical/orders' && r.url.searchParams.get('patientId') === PATIENT_ID,
  ).length;
}

/** The doctor opens the patient's orders; the list is read once. */
async function openOrders() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <OrdersList patientId={PATIENT_ID} />
    </QueryClientProvider>,
  );
  await waitFor(() => expect(reads()).toBe(1));
  return queryClient;
}

beforeEach(() => {
  server = createFakeFetch({ 'GET /api/v1/clinical/orders': paged([]) });
  vi.stubGlobal('fetch', vi.fn(server.fetch));
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: STAFF_USER,
    locked: false,
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('useLiveOrders', () => {
  it.each(['clinical.order.changed', 'clinical.order.placed'])(
    "reads the patient's orders again when the facility is told %s for them",
    async (name) => {
      await openOrders();

      act(() => live.push(FACILITY, name, { id: ORDER_ID, patientId: PATIENT_ID }));

      await waitFor(() => expect(reads()).toBe(2));
    },
  );

  it('leaves the list as it is when told of another patient, another facility or something else', async () => {
    const queryClient = await openOrders();

    act(() => {
      live.push(FACILITY, 'clinical.order.changed', { id: ORDER_ID, patientId: OTHER_PATIENT_ID });
      live.push(OTHER_FACILITY, 'clinical.order.changed', { id: ORDER_ID, patientId: PATIENT_ID });
      live.push(FACILITY, 'dialysis.board.changed', { date: '2026-12-11' });
    });

    // Invalidating marks the list stale and starts its read at once, so neither has happened.
    expect(queryClient.getQueryState(orderQueries.list(PATIENT_ID).queryKey)).toMatchObject({
      isInvalidated: false,
      fetchStatus: 'idle',
    });
    expect(reads()).toBe(1);
  });
});
