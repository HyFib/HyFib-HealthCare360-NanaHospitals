import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import {
  ANSWERS as PHARMACY_RECORDS,
  CAMP_VISITOR,
  CAMP_VISITORS,
  CAMPS_FOR_VISITORS,
} from '@/test/roleAccess/pharmacy';
import { RECORD_ID } from '@/test/roleAccessIds';
import { emptyVitals } from '../emr/vitals';
import {
  campToShow,
  campVitalChips,
  emptyPerson,
  formatCampAge,
  personProblems,
  toRequest,
  toValues,
  type SaveCampVisitorRequest,
} from './campVisitors';

// The people seen at a medical camp: one short form per person, emptied for the next, and what the server is sent.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  localStorage.clear();
});

const VISITORS = `/api/v1/pharmacy/camps/${RECORD_ID}/visitors`;

describe('camp visitor helpers', () => {
  it('opens on the latest open camp already held, not one planned or closed', () => {
    const camp = CAMPS_FOR_VISITORS[0]!;
    const held = { ...camp, id: 'held', campDate: '2026-12-20' };
    const older = { ...camp, id: 'older', campDate: '2026-12-10' };
    const planned = { ...camp, id: 'planned', campDate: '2027-01-05' };
    const closed = { ...camp, id: 'closed', campDate: '2026-12-22', status: 'Closed' as const };
    expect(campToShow([planned, closed, held, older], '2026-12-22')?.id).toBe('held');
    expect(campToShow([planned, closed], '2026-12-22')?.id).toBe('planned');
    expect(campToShow([closed], '2026-12-22')?.id).toBe('closed');
    expect(campToShow([], '2026-12-22')).toBeUndefined();
  });

  it('asks for the name, the age and a phone number or none', () => {
    expect(Object.keys(personProblems(emptyPerson))).toEqual(['name', 'ageYears', 'phone']);
    const person = { ...emptyPerson, name: 'Selvi', ageYears: '38' };
    expect(personProblems({ ...person, phone: '98000 02290' })).toEqual({});
    expect(personProblems({ ...person, noPhone: true })).toEqual({});
    expect(personProblems({ ...person, noPhone: true, ageYears: '131' })).toHaveProperty('ageYears');
    expect(personProblems({ ...person, noPhone: true, ageYears: '1', ageMonths: '14' })).toHaveProperty('ageMonths');
  });

  it('sends months only for a small child, and no phone number once there is none', () => {
    const person = {
      ...emptyPerson,
      name: ' Selvi ',
      ageYears: '38',
      ageMonths: '5',
      phone: '98000 02290',
      noPhone: true,
    };
    expect(toRequest(person, emptyVitals)).toMatchObject({ name: 'Selvi', ageYears: 38, ageMonths: null, phone: null });
    expect(toRequest({ ...person, ageYears: '0' }, emptyVitals).ageMonths).toBe(5);
  });

  it('gives back the same person it was opened with', () => {
    const { person, vitals } = toValues(CAMP_VISITOR);
    expect(toRequest(person, vitals, { version: 3 })).toMatchObject({
      name: CAMP_VISITOR.name,
      phone: CAMP_VISITOR.phone,
      systolicBp: 192,
      temperature: 98.6,
      temperatureUnit: 'Fahrenheit',
      version: 3,
    });
  });

  it('writes ages and a height without a weight', () => {
    expect(formatCampAge({ ageYears: 64, ageMonths: null })).toBe('64 y');
    expect(formatCampAge({ ageYears: 0, ageMonths: 7 })).toBe('7 m');
    expect(formatCampAge({ ageYears: 2, ageMonths: 4 })).toBe('2 y 4 m');
    expect(campVitalChips({ ...CAMP_VISITORS[2]!, heightCm: 160 }).at(-1)?.value).toBe('160 cm');
  });
});

describe('the camp visitors screen', SCREEN_TESTS, () => {
  it('lists the people recorded with their vital signs, and says who has none yet', async () => {
    stubBrowserApis();
    fakeServer({ ...PHARMACY_ANSWERS, ...PHARMACY_RECORDS });
    openScreen('/pharmacy/camp-visitors');

    const table = await screen.findByRole('table', { name: 'People recorded at the camp' }, SLOW);
    expect(await within(table).findByText('Venkatasubramanian Alagarsamy', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('192/124 mmHg')).toBeInTheDocument();
    expect(within(table).getByText('Not taken yet')).toBeInTheDocument();
    expect(screen.getByText(/1 without vital signs/)).toBeInTheDocument();
  });

  it('saves a person from the keyboard, warns of a critical value, and is ready for the next', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST ${VISITORS}`]: {
        id: 'new',
        serialNumber: 4,
        flags: [
          {
            parameter: 'systolicBp',
            value: 200,
            direction: 'High',
            severity: 'Critical',
            message: 'Hypertensive crisis range (≥ 180 systolic)',
          },
        ],
      },
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await waitFor(() => expect(name).toHaveFocus());
    await user.keyboard('{Enter}');
    expect(await screen.findByText("Enter the person's name.")).toBeInTheDocument();
    expect(server.requests.some((r) => r.method === 'POST' && r.url.pathname === VISITORS)).toBe(false);

    await user.type(name, 'Karuppasamy P.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '58');
    await user.type(screen.getByRole('textbox', { name: /^Phone number/ }), '9800005555');
    await user.type(screen.getByRole('spinbutton', { name: 'Systolic' }), '200');
    await user.type(screen.getByRole('spinbutton', { name: 'Diastolic' }), '100{Enter}');

    expect(await screen.findByText(/Saved No\. 4, Karuppasamy P\./, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Show the camp doctor now/)).toBeInTheDocument();
    const sent = server.requests.find((r) => r.method === 'POST' && r.url.pathname === VISITORS)
      ?.body as SaveCampVisitorRequest;
    expect(sent).toMatchObject({
      name: 'Karuppasamy P.',
      ageYears: 58,
      phone: '9800005555',
      noPhone: false,
      systolicBp: 200,
      diastolicBp: 100,
      pulse: null,
      confirmedNotRepeated: false,
    });
    expect(name).toHaveValue('');
    expect(name).toHaveFocus();
  });

  it('holds the form still while a person is being saved, so nothing typed then is lost unseen', async () => {
    stubBrowserApis();
    let answer: (saved: unknown) => void = () => undefined;
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST ${VISITORS}`]: () =>
        new Promise((resolve) => {
          answer = resolve;
        }),
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await user.type(name, 'Karuppasamy P.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '58');
    const phone = screen.getByRole('textbox', { name: /^Phone number/ });
    await user.type(phone, '9800005555{Enter}');
    await waitFor(() => expect(phone).toHaveAttribute('readonly'));
    await user.type(phone, '7');
    expect(phone).toHaveValue('9800005555');
    expect(screen.getByRole('checkbox', { name: 'No phone' })).toBeDisabled();

    answer({ id: 'new', serialNumber: 4, flags: [] });
    expect(await screen.findByText(/Saved No\. 4/, {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(name).not.toHaveAttribute('readonly'));
    expect(name).toHaveFocus();
    await user.keyboard('Next');
    expect(name).toHaveValue('Next');
  });

  it('offers every camp, however many there are', async () => {
    stubBrowserApis();
    const camps = Array.from({ length: 201 }, (_, i) => ({
      ...CAMPS_FOR_VISITORS[0]!,
      id: i === 0 ? RECORD_ID : `camp-${i}`,
      name: `Camp ${i}`,
    }));
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      'GET /api/v1/pharmacy/camps/for-visitors': (request: { url: URL }) => {
        const page = Number(request.url.searchParams.get('page'));
        const pageSize = Number(request.url.searchParams.get('pageSize'));
        return { items: camps.slice((page - 1) * pageSize, page * pageSize), page, pageSize, totalCount: camps.length };
      },
    });
    openScreen('/pharmacy/camp-visitors');

    const choice = await screen.findByRole('combobox', { name: 'Camp' }, SLOW);
    expect(choice.querySelectorAll('option')).toHaveLength(201);
  });

  it('asks before saving someone already recorded with the same name and number', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST ${VISITORS}`]: (request: { body?: unknown }) =>
        (request.body as SaveCampVisitorRequest).confirmedNotRepeated
          ? { id: 'new', serialNumber: 4, flags: [] }
          : json(
              {
                status: 409,
                title: 'Conflict',
                code: 'camp_visitor.repeated',
                detail: 'Selvi M. is already recorded at this camp as No. 1, with the same phone number.',
              },
              409,
            ),
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    await user.type(await screen.findByRole('textbox', { name: /^Name/ }, SLOW), 'Selvi M.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '38');
    await user.type(screen.getByRole('textbox', { name: /^Phone number/ }), '9800002290{Enter}');
    expect(await screen.findByText(/already recorded at this camp as No\. 1/, {}, SLOW)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save anyway' }));

    expect(await screen.findByText(/Saved No\. 4/, {}, SLOW)).toBeInTheDocument();
    expect(server.requests.filter((r) => r.method === 'POST' && r.url.pathname === VISITORS)).toHaveLength(2);
  });

  it('asks before another camp is chosen over a person half typed', async () => {
    stubBrowserApis();
    fakeServer({ ...PHARMACY_ANSWERS, ...PHARMACY_RECORDS });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await user.type(name, 'Karuppasamy');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Camp' }), CAMPS_FOR_VISITORS[1]!.id);
    await user.click(await screen.findByRole('button', { name: 'Stay' }, SLOW));

    // The page is hidden from screen readers until the question has closed.
    expect(await screen.findByRole('textbox', { name: /^Name/ }, SLOW)).toHaveValue('Karuppasamy');
    expect(screen.getByRole('combobox', { name: 'Camp' })).toHaveValue(RECORD_ID);
  });

  it('takes a person entered by mistake off the camp, with the reason', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST ${VISITORS}/${RECORD_ID}/entered-in-error`]: null,
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    await user.click(await screen.findByRole('button', { name: 'Edit No. 2' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: /Edit No\. 2/ }, SLOW);
    await user.click(await within(dialog).findByRole('button', { name: 'Entered in error' }, SLOW));
    await user.type(await screen.findByRole('textbox', { name: /^Reason/ }, SLOW), 'Entered twice');
    await user.click(screen.getByRole('button', { name: 'Take off' }));

    await waitFor(() =>
      expect(server.requests.find((r) => r.url.pathname.endsWith('/entered-in-error'))?.body).toEqual({
        reason: 'Entered twice',
        version: 3,
      }),
    );
  });

  it('corrects a person with the version they were opened at', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`PUT ${VISITORS}/${RECORD_ID}`]: { id: RECORD_ID, serialNumber: 2, flags: [] },
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/camp-visitors');

    await user.click(await screen.findByRole('button', { name: 'Edit No. 2' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: /Edit No\. 2/ }, SLOW);
    const pulse = await within(dialog).findByRole('spinbutton', { name: /^Pulse/ }, SLOW);
    await user.clear(pulse);
    await user.type(pulse, '92');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() =>
      expect(server.requests.find((r) => r.method === 'PUT')?.body).toMatchObject({
        name: CAMP_VISITOR.name,
        phone: CAMP_VISITOR.phone,
        pulse: 92,
        version: 3,
      }),
    );
  });
});
