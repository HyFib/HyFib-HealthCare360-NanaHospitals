import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { MlcRegisterRow } from './api';

// The Emergency MLC register, whole with the shell, against a fake server. Its columns with a width once took more than
// the table had at a 1024 px window, and the patient, alleged cause, police station and doctor columns were left
// nothing: their headings were drawn over each other (reported 14 Dec 2026). jsdom does no layout, so the widths the
// table is given, and the narrowest it may get before it scrolls sideways, are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ROW: MlcRegisterRow = {
  id: '0192a000-0000-7000-8000-00000000b001',
  caseId: '0192a000-0000-7000-8000-00000000b101',
  number: 'NHMLC26000001',
  identifiedAt: '2026-12-14T04:40:00Z',
  patientName: 'Senthil Kumar',
  uhid: 'NH26000201',
  cause: 'RoadTrafficAccident',
  policeStation: 'Theni town',
  intimatedAt: null,
  receivedBy: null,
  intimationOverdue: false,
  doctorName: 'Dr. Meera Iyer',
  isPocso: false,
  reportDueAt: null,
  reportForwardedAt: null,
  reportOverdue: false,
  pocsoSafeguardsMissing: false,
};

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({ 'GET /api/v1/emergency/mlc': [ROW] });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Matches the innermost element whose whole text matches: the UHID is in an element of its own, so it is never cut. */
const wholeText = (pattern: RegExp) => (_: string, element: Element | null) =>
  !!element &&
  pattern.test(element.textContent ?? '') &&
  !Array.from(element.children).some((child) => pattern.test(child.textContent ?? ''));

describe('MLC register columns', SCREEN_TESTS, () => {
  it('gives every column but the patient a width, so none is shared down to nothing, and fits a 1280 px window', async () => {
    openScreen('/emergency/mlc');
    const table = await screen.findByRole('table', { name: 'Medico-legal case register' }, SLOW);
    expect(await within(table).findByText(wholeText(/^Senthil Kumar · NH26000201$/), {}, SLOW)).toBeInTheDocument();

    const headings = within(table).getAllByRole('columnheader');
    const widths = Object.fromEntries(
      headings.map((cell, index) => [cell.textContent || `#${index}`, cell.style.width]),
    );
    expect(widths).toEqual({
      'MLC no.': '130px',
      Patient: '',
      'Alleged cause': '130px',
      'Police informed': '160px',
      'Doctor, report': '160px',
      '#5': '60px',
    });

    // 640 px of widths, the patient's 140 and six cells' padding (6 × 16): under the 950 px or so the register has at
    // a 1280 px window, so that the print button no longer covers "Police informed" (PC check, 20 Dec 2026).
    expect(table.style.getPropertyValue('--hc360-table-min-width')).toBe('876px');
  });

  it('puts the time identified under the MLC number, the police under the station and the report under the doctor', async () => {
    fakeServer({
      'GET /api/v1/emergency/mlc': [
        ROW,
        {
          ...ROW,
          id: '0192a000-0000-7000-8000-00000000b002',
          number: 'NHMLC26000002',
          intimatedAt: '2026-12-14T05:10:00Z',
          receivedBy: 'HC Raman',
          reportDueAt: '2026-12-21T04:40:00Z',
          reportOverdue: true,
        },
      ],
    });
    openScreen('/emergency/mlc');
    const table = await screen.findByRole('table', { name: 'Medico-legal case register' }, SLOW);
    expect(await within(table).findByText('NHMLC26000002', {}, SLOW)).toBeInTheDocument();
    const rows = within(table).getAllByRole('row');
    expect(rows).toHaveLength(3);
    const [pending, informed] = rows.slice(1);
    expect(within(pending!).getByText('NHMLC26000001')).toBeInTheDocument();
    expect(within(pending!).getByText('Theni town')).toBeInTheDocument();
    expect(within(pending!).getByText('Not yet')).toBeInTheDocument();
    expect(within(informed!).getByText(/· HC Raman$/)).toBeInTheDocument();
    expect(within(informed!).getByText('Dr. Meera Iyer')).toBeInTheDocument();
    expect(within(informed!).getByText('Overdue')).toBeInTheDocument();
  });
});
