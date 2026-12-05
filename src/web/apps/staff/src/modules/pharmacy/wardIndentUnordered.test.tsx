import type * as Core from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as WARD_ANSWERS } from '@/test/roleAccess/pharmacy';
import { RECORD_ID } from '@/test/roleAccessIds';
import type { DispensingAlert } from './dispensingSafety';

// A ward indent of a medicine no doctor has ordered for the patient (no prescription line behind it, not on the ward chart),
// which the allergy and interaction check stops (review finding medication-safety-4; SRS revision 2.5). No reason of the
// pharmacist's lets it go (422 medication.order_required): the screen shows what stops it and asks for the doctor's order,
// and once the doctor has written it the same issue goes. No reason is ever sent.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ALLERGY: DispensingAlert = {
  key: 'class-allergy:penicillins:x',
  kind: 'ClassAllergy',
  severity: 'Major',
  isBlocking: true,
  message:
    'ALLERGY: Amoxicillin 500 mg Capsule belongs to Penicillins; the patient is allergic to Penicillins (ANAPHYLAXIS).',
  detail: null,
};

/** The server's refusal of a medicine no doctor ordered: 422 with the code and every finding. */
function orderRequired(): Response {
  return new Response(
    JSON.stringify({
      title: 'Cannot complete this action',
      status: 422,
      code: 'medication.order_required',
      detail: `The allergy and interaction check found what stops this: ${ALLERGY.message} No doctor has ordered it for the patient, so it cannot go over the alert: ask the doctor to write the order, with the clinical reason for going ahead.`,
      data: [ALLERGY],
    }),
    { status: 422, headers: { 'content-type': 'application/problem+json' } },
  );
}

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('an indent of a medicine no doctor ordered, which the allergy check stops', SCREEN_TESTS, () => {
  it('shows what stops it and asks for the doctor’s order, never a reason, and issues it once it is ordered', async () => {
    let ordered = false;
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...WARD_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
      'POST /api/v1/pharmacy/ip-issues': () =>
        ordered
          ? json({ id: '0192a000-0000-7000-8000-00000000f9a3', number: 'IPI2601001', totalAmount: 24 }, 201)
          : orderRequired(),
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/ward-indents/${RECORD_ID}`);

    const issue = await screen.findByRole('button', { name: /to the ward \(F9\)/ }, SLOW);
    await waitFor(() => expect(issue).toBeEnabled(), SLOW);
    await user.click(issue);

    // What stops it, once, and the way on: the doctor's order over the alert. No reason is asked for.
    expect(await screen.findByText(ALLERGY.message, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Ask the doctor to write the order/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /clinical reason/i })).not.toBeInTheDocument();

    // The doctor writes the order over the alert: the medicine is on the ward chart, and the same issue goes.
    ordered = true;
    await waitFor(() => expect(issue).toBeEnabled(), SLOW);
    await user.click(issue);
    expect(await screen.findByRole('dialog', { name: 'Issued to the ward' }, SLOW)).toBeInTheDocument();
    const posts = server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/pharmacy/ip-issues');
    expect(posts).toHaveLength(2);
    for (const post of posts) {
      expect(post.body).not.toHaveProperty('safetyOverrideReason');
    }
  });
});
