import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { paged } from '@/test/fakeApi';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import {
  ANSWERS as CAMP_RECORDS,
  CAMP_VISITOR,
  CAMP_VISITORS,
  CAMPS_FOR_VISITORS,
} from '@/test/roleAccess/camp-records';
import { RECORD_ID } from '@/test/roleAccessIds';
import { emptyVitals } from '../emr/vitals';
import {
  campToShow,
  campVitalChips,
  checkCampFile,
  emptyPerson,
  formatCampAge,
  leadsAddedText,
  personProblems,
  toRequest,
  toValues,
  type CampFileResult,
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

/** Not anyone's: twelve digits whose check digit happens to be right. */
const MADE_UP_AADHAAR = '2345 6789 0124';

const VISITORS = `/api/v1/camp-records/camps/${RECORD_ID}/visitors`;
const ONE_VISITOR = `/api/v1/camp-records/visitors/${RECORD_ID}`;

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

  it('takes an alternate number that is another number, and an Aadhaar number only when it is a real one', () => {
    const person = { ...emptyPerson, name: 'Selvi', ageYears: '38', phone: '98000 02290' };
    expect(personProblems({ ...person, alternatePhone: '98000 06620' })).toEqual({});
    expect(personProblems({ ...person, alternatePhone: '+91 98000 02290' })).toHaveProperty('alternatePhone');
    expect(personProblems({ ...person, alternatePhone: '98000' })).toHaveProperty('alternatePhone');
    expect(personProblems({ ...person, phone: '', noPhone: true, alternatePhone: '98000 02290' })).toEqual({});
    expect(personProblems({ ...person, aadhaar: MADE_UP_AADHAAR, aadhaarConsent: true })).toEqual({});
    expect(Object.keys(personProblems({ ...person, aadhaar: MADE_UP_AADHAAR }))).toEqual(['aadhaarConsent']);
    expect(personProblems({ ...person, aadhaar: '2345 6789 0123', aadhaarConsent: true })).toHaveProperty('aadhaar');
    expect(toRequest({ ...person, aadhaarConsent: true }, emptyVitals)).toMatchObject({
      alternatePhone: null,
      aadhaarNumber: null,
      aadhaarConsent: false,
    });
    expect(toRequest({ ...person, aadhaar: MADE_UP_AADHAAR, removeAadhaar: true }, emptyVitals)).toMatchObject({
      aadhaarNumber: null,
      removeAadhaar: true,
    });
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
      alternatePhone: CAMP_VISITOR.alternatePhone,
      // Only its last digits are known, so what is on record is kept.
      aadhaarNumber: null,
      removeAadhaar: false,
      mayContact: true,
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

describe('an Excel file of camp visitors', () => {
  it('is sent only when it can be the format', () => {
    expect(checkCampFile({ name: 'Visitors.XLSX', size: 9_000 })).toBeNull();
    expect(checkCampFile({ name: 'visitors.xls', size: 9_000 })).toMatch(/\.xlsx/);
    expect(checkCampFile({ name: 'visitors.xlsx', size: 0 })).toBe('The file is empty.');
    expect(checkCampFile({ name: 'visitors.xlsx', size: 6 * 1024 * 1024 })).toMatch(/5 MB/);
  });

  it('says who went to the CRM and why the others did not', () => {
    expect(leadsAddedText({ added: 1, alreadyInCrm: 0, notAgreed: 0, withoutPhone: 0 })).toBe(
      'Added 1 person to the CRM as leads.',
    );
    expect(leadsAddedText({ added: 0, alreadyInCrm: 2, notAgreed: 3, withoutPhone: 1 })).toBe(
      'Nobody new was added to the CRM (2 already there, 3 did not agree to a call, 1 without a phone number).',
    );
  });
});

const UPLOADS = `/api/v1/camp-records/camps/${RECORD_ID}/uploads`;
const TO_CRM = `/api/v1/crm/leads/from-camp/${RECORD_ID}`;
const FOUND: CampFileResult = {
  checked: true,
  people: 3,
  added: 2,
  mayContact: 1,
  alreadyRecorded: [{ row: 2, name: 'Selvi M.', serialNumber: 1 }],
  problems: [],
  critical: [],
};

const excelFile = () => new File(['PK'], 'visitors.xlsx');

/** What each upload asked for: a check of the file (true) or its saving (false). */
const checksOf = (server: ReturnType<typeof fakeServer>) =>
  server.requests
    .filter((r) => r.method === 'POST' && r.url.pathname === UPLOADS)
    .map((r) => (r.body as FormData).get('dryRun') === 'true');

describe('uploading camp visitors from Excel', SCREEN_TESTS, () => {
  it('shows what is in the file, then saves it and adds those who agreed to the CRM', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${UPLOADS}`]: (request: { body?: unknown }) =>
        (request.body as FormData).get('dryRun') === 'true'
          ? FOUND
          : {
              ...FOUND,
              checked: false,
              critical: [{ row: 3, name: 'Alagar S.', serialNumber: 4, messages: ['Hypertensive crisis range'] }],
            },
      [`POST ${TO_CRM}`]: { added: 1, alreadyInCrm: 0, notAgreed: 2, withoutPhone: 0 },
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.upload(await screen.findByLabelText('Filled Excel file', {}, SLOW), excelFile());
    expect(await screen.findByText(/1 already recorded at this camp, 2 to add/, {}, SLOW)).toBeInTheDocument();
    expect(checksOf(server)).toEqual([true]);
    expect(screen.getByRole('checkbox', { name: /1 person who agreed to a call/ })).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Save 2 people' }));

    expect(await screen.findByText(/Saved 2 people/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Added 1 person to the CRM as leads/)).toBeInTheDocument();
    expect(screen.getByText(/No\. 4, Alagar S\.: Hypertensive crisis range/)).toBeInTheDocument();
    expect(checksOf(server)).toEqual([true, false]);
    expect(server.requests.filter((r) => r.url.pathname === TO_CRM)).toHaveLength(1);
  });

  it('leaves the CRM alone when that is unticked', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${UPLOADS}`]: (request: { body?: unknown }) => ({
        ...FOUND,
        checked: (request.body as FormData).get('dryRun') === 'true',
      }),
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.upload(await screen.findByLabelText('Filled Excel file', {}, SLOW), excelFile());
    await user.click(await screen.findByRole('checkbox', { name: /agreed to a call/ }, SLOW));
    await user.click(screen.getByRole('button', { name: 'Save 2 people' }));

    expect(await screen.findByText(/Saved 2 people/, {}, SLOW)).toBeInTheDocument();
    expect(server.requests.some((r) => r.url.pathname === TO_CRM)).toBe(false);
  });

  it('says they are saved when the CRM does not answer', async () => {
    stubBrowserApis();
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${UPLOADS}`]: (request: { body?: unknown }) => ({
        ...FOUND,
        checked: (request.body as FormData).get('dryRun') === 'true',
      }),
      [`POST ${TO_CRM}`]: () => json({ status: 500, title: 'Error' }, 500),
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.upload(await screen.findByLabelText('Filled Excel file', {}, SLOW), excelFile());
    await user.click(await screen.findByRole('button', { name: 'Save 2 people' }, SLOW));

    expect(await screen.findByText(/They are saved, but could not be added to the CRM/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Saved 2 people/)).toBeInTheDocument();
  });

  it('lists the cells to correct and offers no save', async () => {
    stubBrowserApis();
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${UPLOADS}`]: {
        ...FOUND,
        problems: [{ row: 4, column: 'Phone number (or None)', message: 'Write the phone number, or None.' }],
      },
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.upload(await screen.findByLabelText('Filled Excel file', {}, SLOW), excelFile());

    const table = within(await screen.findByRole('region', { name: 'Cells to correct' }, SLOW));
    expect(table.getByRole('row', { name: /4 Phone number \(or None\) Write the phone number/ })).toBeInTheDocument();
    expect(screen.getByText(/Nothing is saved yet/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Save \d/ })).not.toBeInTheDocument();
  });

  it('says why a file is refused', async () => {
    stubBrowserApis();
    const refusal = 'This file was made for camp NHMC260009, not this one.';
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${UPLOADS}`]: () => json({ status: 400, title: 'Check the file', errors: { file: [refusal] } }, 400),
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.upload(await screen.findByLabelText('Filled Excel file', {}, SLOW), excelFile());
    expect(await screen.findByText(refusal, {}, SLOW)).toBeInTheDocument();
  });

  it('is not offered at a closed camp', async () => {
    stubBrowserApis();
    const camp = { ...CAMPS_FOR_VISITORS[0]!, status: 'Closed' as const };
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      'GET /api/v1/camp-records/camps': paged([camp]),
      [`GET /api/v1/camp-records/camps/${RECORD_ID}`]: camp,
    });
    openScreen('/camp-records/enter');

    expect(await screen.findByRole('combobox', { name: 'Camp' }, SLOW)).toBeInTheDocument();
    expect(await screen.findByText(/closed/i, { selector: 'span, div, p' }, SLOW)).toBeInTheDocument();
    expect(screen.queryByLabelText('Filled Excel file')).not.toBeInTheDocument();
  });
});

describe('recording camp visitors', SCREEN_TESTS, () => {
  it('shows how many are recorded, and nobody by name', async () => {
    stubBrowserApis();
    const server = fakeServer({ ...PHARMACY_ANSWERS, ...CAMP_RECORDS });
    openScreen('/camp-records/enter');

    expect(await screen.findByText(/1 without vital signs/, {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(server.requests.some((r) => r.url.pathname.startsWith('/api/v1/camp-records/visitors'))).toBe(false);
  });

  it('shows whoever only enters people the camp, and not how many came', async () => {
    stubBrowserApis();
    const camp = { ...CAMPS_FOR_VISITORS[0]!, doctorName: null, peopleRecorded: null, withoutVitals: null };
    fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      'GET /api/v1/camp-records/camps': paged([camp]),
      [`GET /api/v1/camp-records/camps/${RECORD_ID}`]: camp,
    });
    openScreen('/camp-records/enter');

    expect(await screen.findByRole('textbox', { name: /^Name/ }, SLOW)).toBeInTheDocument();
    expect(screen.getByText(`${camp.number} · ${camp.place}`)).toBeInTheDocument();
    expect(screen.queryByText(/recorded|without vital signs/)).not.toBeInTheDocument();
  });

  it('lets whoever entered a person correct them, from what they typed', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${VISITORS}`]: { id: RECORD_ID, serialNumber: 4, flags: [], version: 7 },
      [`PUT ${ONE_VISITOR}`]: { id: RECORD_ID, serialNumber: 4, flags: [], version: 8 },
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    await user.type(await screen.findByRole('textbox', { name: /^Name/ }, SLOW), 'Karuppasami P.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '58');
    await user.type(screen.getByRole('textbox', { name: /^Phone number/ }), '9800005555');
    await user.type(screen.getByRole('textbox', { name: /^Alternate number/ }), '9800006620');
    await user.type(screen.getByRole('textbox', { name: /^Aadhaar number/ }), `${MADE_UP_AADHAAR}{Enter}`);
    expect(await screen.findByText(/Tick "The person agreed"/, {}, SLOW)).toBeInTheDocument();
    expect(server.requests.some((r) => r.method === 'POST' && r.url.pathname === VISITORS)).toBe(false);
    await user.click(screen.getByRole('checkbox', { name: 'The person agreed' }));
    await user.click(screen.getByRole('button', { name: /^Save/ }));
    await user.click(await screen.findByRole('button', { name: 'Correct this entry' }, SLOW));

    const dialog = await screen.findByRole('dialog', { name: /Edit No\. 4/ }, SLOW);
    expect(within(dialog).queryByRole('button', { name: 'Entered in error' })).not.toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Aadhaar number/ })).toHaveValue('');
    expect(within(dialog).getByText(/On file: XXXX XXXX/)).toBeInTheDocument();
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await user.clear(name);
    await user.type(name, 'Karuppasamy P.');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText(/Saved No\. 4, Karuppasamy P\./, {}, SLOW)).toBeInTheDocument();
    expect(server.requests.find((r) => r.method === 'POST' && r.url.pathname === VISITORS)?.body).toMatchObject({
      alternatePhone: '9800006620',
      aadhaarNumber: MADE_UP_AADHAAR,
      aadhaarConsent: true,
    });
    expect(server.requests.find((r) => r.method === 'PUT')?.body).toMatchObject({
      name: 'Karuppasamy P.',
      phone: '9800005555',
      alternatePhone: '9800006620',
      aadhaarNumber: null,
      removeAadhaar: false,
      version: 7,
    });
  });

  it('saves a person from the keyboard, warns of a critical value, and is ready for the next', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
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
    openScreen('/camp-records/enter');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await waitFor(() => expect(name).toHaveFocus());
    await user.keyboard('{Enter}');
    expect(await screen.findByText("Enter the person's name.")).toBeInTheDocument();
    expect(server.requests.some((r) => r.method === 'POST' && r.url.pathname === VISITORS)).toBe(false);

    await user.type(name, 'Karuppasamy P.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '58');
    await user.type(screen.getByRole('textbox', { name: /^Phone number/ }), '9800005555');
    await user.click(screen.getByRole('checkbox', { name: /^Agreed that the hospital may call them/ }));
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
      mayContact: true,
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
      ...CAMP_RECORDS,
      [`POST ${VISITORS}`]: () =>
        new Promise((resolve) => {
          answer = resolve;
        }),
    });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await user.type(name, 'Karuppasamy P.');
    await user.type(screen.getByRole('spinbutton', { name: /^Age/ }), '58');
    const phone = screen.getByRole('textbox', { name: /^Phone number/ });
    await user.type(phone, '9800005555{Enter}');
    await waitFor(() => expect(phone).toHaveAttribute('readonly'));
    await user.type(phone, '7');
    expect(phone).toHaveValue('9800005555');
    expect(screen.getByRole('checkbox', { name: 'No phone' })).toBeDisabled();

    answer({ id: 'new', serialNumber: 4, flags: [], version: 1 });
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
      ...CAMP_RECORDS,
      'GET /api/v1/camp-records/camps': (request: { url: URL }) => {
        const page = Number(request.url.searchParams.get('page'));
        const pageSize = Number(request.url.searchParams.get('pageSize'));
        return { items: camps.slice((page - 1) * pageSize, page * pageSize), page, pageSize, totalCount: camps.length };
      },
    });
    openScreen('/camp-records/enter');

    const choice = await screen.findByRole('combobox', { name: 'Camp' }, SLOW);
    expect(choice.querySelectorAll('option')).toHaveLength(201);
  });

  it('asks before saving someone already recorded with the same name and number', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${VISITORS}`]: (request: { body?: unknown }) =>
        (request.body as SaveCampVisitorRequest).confirmedNotRepeated
          ? { id: 'new', serialNumber: 4, flags: [], version: 1 }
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
    openScreen('/camp-records/enter');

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
    fakeServer({ ...PHARMACY_ANSWERS, ...CAMP_RECORDS });
    const user = userEvent.setup();
    openScreen('/camp-records/enter');

    const name = await screen.findByRole('textbox', { name: /^Name/ }, SLOW);
    await user.type(name, 'Karuppasamy');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Camp' }), CAMPS_FOR_VISITORS[1]!.id);
    await user.click(await screen.findByRole('button', { name: 'Stay' }, SLOW));

    // The page is hidden from screen readers until the question has closed.
    expect(await screen.findByRole('textbox', { name: /^Name/ }, SLOW)).toHaveValue('Karuppasamy');
    expect(screen.getByRole('combobox', { name: 'Camp' })).toHaveValue(RECORD_ID);
  });
});

describe('the camp records screen', SCREEN_TESTS, () => {
  it('lists everyone recorded with their camp and vital signs, and until when they are kept', async () => {
    stubBrowserApis();
    fakeServer({ ...PHARMACY_ANSWERS, ...CAMP_RECORDS });
    openScreen('/camp-records');

    const table = await screen.findByRole('table', { name: 'People recorded at camps' }, SLOW);
    expect(await within(table).findByText('Venkatasubramanian Alagarsamy', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('192/124 mmHg')).toBeInTheDocument();
    expect(within(table).getByText('Aadhaar ending 0019')).toBeInTheDocument();
    expect(within(table).getAllByText('Not taken yet')).not.toHaveLength(0);
    expect(within(table).getAllByText(/^Kept until/)).toHaveLength(CAMP_VISITORS.length);
  });

  it('finds a person by a number at every camp, and keeps the number out of the address', async () => {
    stubBrowserApis();
    const server = fakeServer({ ...PHARMACY_ANSWERS, ...CAMP_RECORDS });
    const user = userEvent.setup();
    const { router } = openScreen('/camp-records');

    await user.type(await screen.findByRole('searchbox', { name: /^Mobile number/ }, SLOW), '9800006620');
    await waitFor(() => {
      const asked = server.requests.filter((r) => r.url.pathname === '/api/v1/camp-records/visitors').at(-1);
      expect(asked?.url.searchParams.get('search')).toBe('9800006620');
      expect(asked?.url.searchParams.get('camp')).toBeNull();
    });
    expect(router.state.location.href).toBe('/camp-records');
  });

  it('adds a chosen camp to the CRM, and offers it only once a camp is chosen', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${TO_CRM}`]: { added: 2, alreadyInCrm: 0, notAgreed: 1, withoutPhone: 0 },
    });
    const user = userEvent.setup();
    const { router } = openScreen('/camp-records');

    await screen.findByRole('table', { name: 'People recorded at camps' }, SLOW);
    expect(screen.queryByRole('button', { name: 'Add to CRM' })).not.toBeInTheDocument();
    await router.navigate({ to: '/camp-records', search: { camp: RECORD_ID } as never });
    await user.click(await screen.findByRole('button', { name: 'Add to CRM' }, SLOW));

    expect(await screen.findByText(/Added 2 people to the CRM as leads/, {}, SLOW)).toBeInTheDocument();
    expect(server.requests.some((r) => r.method === 'POST' && r.url.pathname === TO_CRM)).toBe(true);
  });

  it('takes a person entered by mistake off the camp, with the reason', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...CAMP_RECORDS,
      [`POST ${ONE_VISITOR}/entered-in-error`]: null,
    });
    const user = userEvent.setup();
    openScreen('/camp-records');

    await user.click(await screen.findByRole('button', { name: /^Edit No\. 2,/ }, SLOW));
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
      ...CAMP_RECORDS,
      [`PUT ${ONE_VISITOR}`]: { id: RECORD_ID, serialNumber: 2, flags: [], version: 4 },
    });
    const user = userEvent.setup();
    openScreen('/camp-records');

    await user.click(await screen.findByRole('button', { name: /^Edit No\. 2,/ }, SLOW));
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
