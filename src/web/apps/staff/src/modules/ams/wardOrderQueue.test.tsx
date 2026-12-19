import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/ams';
import type { AntimicrobialApproval } from './api';

// The stewardship queue lists a restricted antibiotic ordered on the MAR beside the prescriptions', marked as a ward order,
// and a request withdrawn when its order stopped, with the reason, and nothing to decide on it.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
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

describe('the stewardship queue', SCREEN_TESTS, () => {
  it('marks a request raised by a ward order, which has no prescription number to show', async () => {
    const [prescribed] = ANSWERS['GET /api/v1/ams/approvals'] as AntimicrobialApproval[];
    const ward: AntimicrobialApproval = {
      ...prescribed!,
      id: '0192a000-0000-7000-8000-0000000000a6',
      patientName: 'Mohan R',
      prescriptionNumber: 'Ward order',
      wardOrder: true,
    };
    fakeServer({ ...ANSWERS, 'GET /api/v1/ams/approvals': [prescribed, ward] });
    openScreen('/ams');

    expect(await screen.findByText(wholeText(/^Mohan R · .* · IP · ward order$/), {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(wholeText(/^Kavitha S · NH26000110 · IP$/))).toBeInTheDocument();
  });

  it('shows a request withdrawn when its order stopped, with the reason, and offers no decision on it', async () => {
    const [prescribed] = ANSWERS['GET /api/v1/ams/approvals'] as AntimicrobialApproval[];
    const withdrawn: AntimicrobialApproval = {
      ...prescribed!,
      id: '0192a000-0000-7000-8000-0000000000a7',
      patientName: 'Mohan R',
      prescriptionNumber: 'Ward order',
      wardOrder: true,
      status: 'Withdrawn',
      withdrawnAt: new Date(Date.now() - 3_600_000).toISOString(),
      withdrawnReason: 'Order stopped: changed to ceftriaxone',
    };
    fakeServer({ ...ANSWERS, 'GET /api/v1/ams/approvals': [withdrawn] });
    const user = userEvent.setup();
    openScreen('/ams?queue=All');

    await user.click(await screen.findByText(wholeText(/^Mohan R · .* · ward order$/), {}, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(
      within(dialog).getByText(/Withdrawn before the team decided.*Order stopped: changed to ceftriaxone/),
    ).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Record the review' })).not.toBeInTheDocument();
    expect(screen.getByText('Withdrawn')).toBeInTheDocument();
  });
});
