import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { FormFRegister } from '@/modules/radiology/api';
import { ANSWERS } from '@/test/roleAccess/radiology';

// The Form F register, whole with the shell, against a fake server. With "MTP indicated" in a column of its own it was
// 91 px too wide at a 1280 px window, and the doctor half out of view (PC check of 21 Dec 2026). It is now under the
// result. jsdom does no layout, so the columns and where each fact is are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const REGISTER_PATH = 'GET /api/v1/radiology/form-f/register';
const register = ANSWERS[REGISTER_PATH] as FormFRegister;
const declared = register.rows[0]!;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({
    ...ANSWERS,
    [REGISTER_PATH]: {
      ...register,
      rows: [
        declared,
        {
          ...declared,
          id: '0192a000-0000-7000-8000-000000005f32',
          formNumber: 'NHFF26000013',
          status: 'Completed',
          procedureDate: declared.procedureDate ?? '2026-10-14',
          result: 'Single live intrauterine pregnancy',
          mtpIndicated: true,
          doctorName: 'Dr. Meera Iyer',
        },
      ],
    } satisfies FormFRegister,
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('Form F register columns', SCREEN_TESTS, () => {
  it('says under the result whether an MTP is indicated, once the form is completed', async () => {
    openScreen('/radiology/form-f');
    const table = await screen.findByRole('table', { name: 'Form F register' }, SLOW);
    expect(await within(table).findByText('NHFF26000013', {}, SLOW)).toBeInTheDocument();

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Form', 'Woman', 'Pregnancy', 'Referred by', 'Indications', 'Result', 'Doctor']);

    const completed = within(table).getByText('NHFF26000013').closest('tr')!;
    expect(within(completed).getByText('Single live intrauterine pregnancy')).toBeInTheDocument();
    expect(within(completed).getByText('MTP indicated: Yes')).toBeInTheDocument();
    expect(within(completed).getByText(declared.uhid)).toBeInTheDocument();
    const open = within(table).getByText(declared.formNumber).closest('tr')!;
    expect(within(open).queryByText(/^MTP indicated/)).toBeNull();
  });
});
