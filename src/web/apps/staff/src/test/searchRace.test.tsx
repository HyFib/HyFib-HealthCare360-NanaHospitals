import type * as Core from '@hc360/core';
import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { FRONT_OFFICE_ANSWERS, PATIENTS } from './accessibility/fixtures/frontOffice';
import { ENTRY_ID, PHARMACY_ANSWERS, QUEUE } from './accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from './appScreen';

// A list page writes its search text into the address 0.3 s after the typing stops. A row clicked within that pause
// opened its record, and then the list, still on screen while the record's page loaded, wrote the text and took the
// user back to the list (docs/reviews/FIXES-2026-12-06.md). The end-to-end journeys met it at the pharmacy queue and
// on Find patient, and a slowed browser met it two runs in three. Here the pause runs out, on a fake clock, while the
// record's page is still loading.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

/**
 * Types `text` in the search box and clicks `row` at once, then lets the pause after typing run out before the click's
 * page has loaded; resolves with where the router ends.
 */
async function typeThenClickAtOnce(
  router: ReturnType<typeof openScreen>['router'],
  box: HTMLElement,
  text: string,
  row: HTMLElement,
) {
  const started = new Promise<void>((resolve) => {
    const stop = router.subscribe('onBeforeNavigate', () => {
      stop();
      resolve();
    });
  });
  const ended = new Promise<string>((resolve) => {
    const stop = router.subscribe('onResolved', (event) => {
      stop();
      resolve(event.toLocation.pathname);
    });
  });
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  fireEvent.change(box, { target: { value: text } });
  fireEvent.click(row);
  // The click's own work (the leave guard's question whether anything would be lost, then the router's start) runs in
  // the browser before any timer can; the pause then runs out while the record's page is still loading.
  await started;
  act(() => vi.advanceTimersByTime(1000));
  vi.useRealTimers();
  return ended;
}

describe('a row clicked before the search box has written its text into the address', SCREEN_TESTS, () => {
  beforeEach(() => stubBrowserApis());
  afterEach(() => {
    vi.useRealTimers();
    cleanup();
    vi.unstubAllGlobals();
  });

  it('opens the patient from Find patient', async () => {
    const asha = PATIENTS[0]!;
    fakeServer(FRONT_OFFICE_ANSWERS);
    const { router } = openScreen('/patients');
    const box = await screen.findByRole('searchbox', { name: 'Search patients' }, SLOW);
    const row = (await screen.findByText(asha.uhid, {}, SLOW)).closest('tr')!;

    expect(await typeThenClickAtOnce(router, box, asha.uhid, row)).toBe(`/patients/${asha.id}`);
    expect(router.state.location.pathname).toBe(`/patients/${asha.id}`);
  });

  it('opens the prescription from the pharmacy queue', async () => {
    const entry = QUEUE.find((e) => e.id === ENTRY_ID)!;
    fakeServer(PHARMACY_ANSWERS);
    const { router } = openScreen('/pharmacy/queue');
    const box = await screen.findByRole('searchbox', { name: 'Search the queue' }, SLOW);
    const row = (await screen.findByText(entry.prescriptionNumber, {}, SLOW)).closest('tr')!;

    expect(await typeThenClickAtOnce(router, box, entry.prescriptionNumber, row)).toBe(`/pharmacy/queue/${ENTRY_ID}`);
    expect(router.state.location.pathname).toBe(`/pharmacy/queue/${ENTRY_ID}`);
  });
});

describe('the search box and the address', SCREEN_TESTS, () => {
  beforeEach(() => stubBrowserApis());
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  const q = (router: ReturnType<typeof openScreen>['router']) => (router.state.location.search as { q?: string }).q;

  it('writes the text after the typing stops, trimmed, in place of the entry it is on', async () => {
    fakeServer(FRONT_OFFICE_ANSWERS);
    const { router } = openScreen('/patients');
    const box = await screen.findByRole('searchbox', { name: 'Search patients' }, SLOW);
    const entries = router.history.length;

    fireEvent.change(box, { target: { value: '  Asha  ' } });
    expect(box).toHaveValue('  Asha  ');
    await waitFor(() => expect(q(router)).toBe('Asha'));
    expect(router.history.length).toBe(entries);
  });

  it('takes a change of the address from outside (a link, Back) and does not write it back', async () => {
    fakeServer(FRONT_OFFICE_ANSWERS);
    const { router } = openScreen('/patients?q=Asha');
    const box = await screen.findByRole('searchbox', { name: 'Search patients' }, SLOW);
    expect(box).toHaveValue('Asha');

    await act(() => router.navigate({ to: '/patients', search: { q: 'Ravi' } }));
    await waitFor(() => expect(box).toHaveValue('Ravi'));
    act(() => router.history.back());
    await waitFor(() => expect(box).toHaveValue('Asha'));

    const written: string[] = [];
    const stop = router.subscribe('onBeforeNavigate', (event) => written.push(event.toLocation.href));
    await new Promise((resolve) => setTimeout(resolve, 800));
    stop();
    expect(written).toEqual([]);
    expect(q(router)).toBe('Asha');
  });
});
