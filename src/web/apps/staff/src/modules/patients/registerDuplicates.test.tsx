import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { FRONT_OFFICE_ANSWERS } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import type { DuplicateCandidate, RegisterPatientRequest } from './api';

// FO-01: registering a patient the server finds likely registered already. The desk is shown the records found and,
// to register the patient anyway as somebody else, says why (at least 10 characters, kept in the audit trail); the
// registration carries the records it was shown, so one registered since by another desk is shown too.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const LAKSHMI: DuplicateCandidate = {
  id: '0192a000-0000-7000-8000-000000000301',
  uhid: 'NH26000123',
  fullName: 'Lakshmi Devi',
  gender: 'Female',
  age: '52 Y',
  phoneMasked: '98XXXXXX10',
  score: 90,
  reason: 'Same mobile number and first name',
};

const SINCE: DuplicateCandidate = {
  ...LAKSHMI,
  id: '0192a000-0000-7000-8000-000000000302',
  uhid: 'NH26000456',
  score: 85,
};

const possibleDuplicate = (candidates: DuplicateCandidate[], detail = 'This patient may already be registered.') =>
  new Response(
    JSON.stringify({ title: 'Conflict', status: 409, code: 'patient.possible_duplicate', detail, data: candidates }),
    {
      status: 409,
      headers: { 'content-type': 'application/problem+json' },
    },
  );

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function fillAndSave() {
  const user = userEvent.setup();
  openScreen('/patients/register');
  await user.type(await screen.findByRole('textbox', { name: /^First name/ }, SLOW), 'Lakshmi');
  await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Devi');
  await user.click(screen.getByRole('radio', { name: 'Female' }));
  await user.click(screen.getByRole('radio', { name: 'Age only' }));
  await user.type(await screen.findByLabelText(/^Years/), '52');
  await user.type(screen.getByRole('textbox', { name: /^Mobile number/ }), '9876543210');
  await user.keyboard('{Control>}s{/Control}');
  return user;
}

describe('a registration the duplicate check holds (FO-01)', SCREEN_TESTS, () => {
  it('registers somebody else only with a reason, and names the records the desk was shown', async () => {
    const server = fakeServer({
      ...FRONT_OFFICE_ANSWERS,
      'POST /api/v1/patients/duplicates': [],
      'POST /api/v1/patients': (request: FakeRequest) =>
        (request.body as RegisterPatientRequest).confirmedNotDuplicate
          ? { id: '0192a000-0000-7000-8000-000000000009', uhid: 'NH26000301' }
          : possibleDuplicate([LAKSHMI]),
    });
    const user = await fillAndSave();

    const dialog = await screen.findByRole('dialog', { name: 'This patient may already be registered' }, SLOW);
    expect(within(dialog).getByText('Lakshmi Devi')).toBeInTheDocument();
    const register = within(dialog).getByRole('button', { name: "It's a different person, register" });
    expect(register).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Why is this a different person/ }), 'Too short');
    expect(register).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Why is this a different person/ }), ': her sister');
    await user.click(register);

    expect(await screen.findByRole('dialog', { name: 'Patient registered' }, SLOW)).toBeInTheDocument();
    const confirmed = server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/patients').at(-1);
    expect(confirmed?.body).toMatchObject({
      confirmedNotDuplicate: true,
      notDuplicateReason: 'Too short: her sister',
      notDuplicateOf: [LAKSHMI.id],
    });
  });

  it('shows a record another desk registered after the desk looked, before it confirms again', async () => {
    let asked = 0;
    fakeServer({
      ...FRONT_OFFICE_ANSWERS,
      'POST /api/v1/patients/duplicates': [],
      'POST /api/v1/patients': () => {
        asked += 1;
        return asked === 1
          ? possibleDuplicate([LAKSHMI])
          : possibleDuplicate(
              [LAKSHMI, SINCE],
              'Another record that may be this patient was registered after the matches were shown.',
            );
      },
    });
    const user = await fillAndSave();

    const dialog = await screen.findByRole('dialog', { name: 'This patient may already be registered' }, SLOW);
    await user.type(
      within(dialog).getByRole('textbox', { name: /Why is this a different person/ }),
      'Her sister, another person',
    );
    await user.click(within(dialog).getByRole('button', { name: "It's a different person, register" }));

    expect(await within(dialog).findByText('NH26000456', { exact: false })).toBeInTheDocument();
    expect(within(dialog).getByText(/registered after the matches were shown/)).toBeInTheDocument();
  });
});
