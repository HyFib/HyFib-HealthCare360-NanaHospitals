import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/privacy';

// The privacy tables, whole with the shell, against a fake server. At a 1280 px window each was wider than its box, and
// the pinned Status, Review or row buttons covered its last columns or they were out of view (PC check of 21 Dec 2026).
// Facts now sit under the column they belong with. jsdom does no layout, so the columns and where each fact is are
// checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer(ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent)
    .filter(Boolean);

const rowOf = (table: HTMLElement, text: string) => within(table).getByText(text).closest('tr')!;

describe('privacy tables at a 1280 px window', SCREEN_TESTS, () => {
  it('lists requests with the date received under the reply-by date, in one column fewer', async () => {
    openScreen('/privacy/requests');
    const table = await screen.findByRole('table', { name: 'Privacy requests' }, SLOW);
    expect(await within(table).findByText('DPR-26-00017', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Number', 'Type', 'Patient', 'Reply by', 'Identity', 'Owner', 'Status']);

    const asha = rowOf(table, 'DPR-26-00017');
    expect(within(asha).getByText('At the front desk')).toBeInTheDocument();
    expect(within(asha).getByText('NH26000123')).toBeInTheDocument();
    expect(within(asha).getByText(/^Received \d/)).toBeInTheDocument();
  });

  it('lets the changes asked for fit the 584 px or so they have, with Accept and Decline stacked', async () => {
    openScreen('/privacy/requests/0192a000-0000-7000-8000-00000000f0f0');
    const table = await screen.findByRole('table', { name: 'Changes asked for' }, SLOW);
    expect(headingsOf(table)).toEqual(['Detail', 'On record when asked', 'Asked for', 'Decision', 'Decide']);
    expect(within(rowOf(table, 'Date of birth')).getByRole('button', { name: /Accept the change/ })).toBeVisible();
    // Four shared columns at 96 px, Decide's 96 and five cells' padding (5 × 16): under the 584 px or so of the box.
    expect(table.style.getPropertyValue('--hc360-plain-min-width')).toBe('560px');
  });

  it('puts how long records are kept under the request and the UHID under the name, waiting for review', async () => {
    openScreen('/privacy/retention');
    const table = await screen.findByRole('table', { name: 'Erasure requests with records kept by law' }, SLOW);
    expect(headingsOf(table)).toEqual(['Request', 'Patient', 'Review']);

    const fatima = rowOf(table, 'DPR-26-00011');
    expect(within(fatima).getByText('Fatima Sheikh')).toBeInTheDocument();
    expect(within(fatima).getByText('NH26000140')).toBeInTheDocument();
    expect(within(fatima).getByText(/^Kept until \d/)).toBeInTheDocument();
  });

  it('lists the people affected by a breach with the UHID under the name and the e-mail under the mobile', async () => {
    openScreen('/privacy/breaches/0192a000-0000-7000-8000-00000000f0f0');
    const table = await screen.findByRole('table', { name: 'People affected' }, SLOW);
    expect(await within(table).findByText('Lakshmi Narayanan', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Patient', 'Contact', 'Notice']);

    const ravi = rowOf(table, 'Ravi Shankar');
    expect(within(ravi).getByText('NH26000124')).toBeInTheDocument();
    expect(within(ravi).getByText('Mobile ending 9721')).toBeInTheDocument();
    expect(within(ravi).getByText('E-mail on record')).toBeInTheDocument();
    const lakshmi = rowOf(table, 'Lakshmi Narayanan');
    expect(within(lakshmi).getByText('No e-mail')).toBeInTheDocument();
    const suresh = rowOf(table, 'Suresh Patil');
    expect(within(suresh).getByText('No mobile')).toBeInTheDocument();
  });
});
