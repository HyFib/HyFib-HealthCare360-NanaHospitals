import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inpatient';
import { WARD_ID } from '@/test/roleAccessIds';
import type { WardDto } from './api';

// Admissions, Housekeeping and Wards and beds, whole with the shell, against a fake server. At a 1280 px window each was
// wider than its box, and the columns kept at the right covered the last ones (PC check of 21 Dec 2026). Facts now sit
// under the column they belong with; jsdom does no layout, so the columns and where each fact is are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const WARD: WardDto = {
  id: WARD_ID,
  code: 'GWM',
  name: 'General Ward — Male',
  type: 'General',
  floor: '1',
  block: null,
  genderPolicy: 'MaleOnly',
  nurseStation: null,
  phone: null,
  departmentId: null,
  bedServiceItemId: '0192a000-0000-7000-8000-00000000e0f1',
  bedServiceCode: 'BED-GEN',
  displayOrder: 0,
  isActive: true,
  notes: null,
  totalBeds: 12,
  occupiedBeds: 7,
  version: 1,
};

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({ ...ANSWERS, 'GET /api/v1/inpatient/wards': [WARD] });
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

describe('in-patient list columns', SCREEN_TESTS, () => {
  it('puts the time admitted under the IP number on Admissions', async () => {
    openScreen('/inpatient/admissions');
    const table = await screen.findByRole('table', { name: 'Admissions' }, SLOW);
    expect(await within(table).findByText('IP2600231', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual([
      'IP number, admitted',
      'Patient',
      'Ward · bed',
      'Consultant',
      'Day',
      'Payment',
      'Status',
    ]);
    const row = within(table).getByText('IP2600231').closest('tr')!;
    expect(within(row).getByText(/\d{4}/, { selector: '.fui-Caption1' })).toBeInTheDocument();
  });

  it('puts the time requested under the time waiting on Housekeeping', async () => {
    openScreen('/inpatient/housekeeping');
    const table = await screen.findByRole('table', { name: 'Beds to clean' }, SLOW);
    expect(await within(table).findByText('GWM-06', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Bed', 'Reason', 'Waiting', 'Notes', 'Status']);
    expect(within(table).getAllByText(/^Requested /)).toHaveLength(2);
  });

  it('puts the tariff under the ward on Wards and beds', async () => {
    openScreen('/inpatient/setup');
    const wards = await screen.findByRole('table', { name: 'Wards' }, SLOW);
    expect(await within(wards).findByText(/Tariff BED-GEN/, {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(wards)).toEqual(['Ward', 'Beds', 'Status']);
    expect(within(wards).getByText('Selected')).toBeInTheDocument();
    expect(within(wards).getByText('7/12')).toBeInTheDocument();

    const beds = await screen.findByRole('table', { name: 'Beds' }, SLOW);
    expect(headingsOf(beds)).toEqual(['Bed', 'Room', 'Equipment', 'Order', 'Status']);
  });
});
