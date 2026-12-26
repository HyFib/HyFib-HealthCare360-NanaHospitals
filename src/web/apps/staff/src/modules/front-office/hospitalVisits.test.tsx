import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS, MANAGEMENT_VISIT, REPAIR_VISIT } from '@/test/roleAccess/front-office';
import { canRecordRepair, emptyVisit, passKindLabel, toVisitRequest, visitIsComplete } from './hospitalVisits';

// People who come to meet the management or for repair work, in the visitor register: what is asked for each, what the
// server is sent, and that a repair person leaves with what they did recorded.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const VISITS = '/api/v1/front-office/hospital-visits';
const REPAIR_DONE = `${VISITS}/${REPAIR_VISIT.id}/repair-done`;

beforeEach(() => {
  stubBrowserApis();
  vi.stubGlobal('print', () => undefined);
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('management and repair visits', () => {
  it('needs whom and why for the management, and what and where for a repair', () => {
    const meeting = { ...emptyVisit, visitorName: 'Test Visitor', personToMeet: 'Director', purpose: 'Contract' };
    expect(visitIsComplete(meeting)).toBe(true);
    expect(visitIsComplete({ ...meeting, personToMeet: ' ' })).toBe(false);
    expect(visitIsComplete({ ...meeting, purpose: '' })).toBe(false);
    expect(visitIsComplete({ ...meeting, phone: '12' })).toBe(false);

    const repair = { ...meeting, kind: 'Repair' as const, personToMeet: '', purpose: 'AC not cooling' };
    expect(visitIsComplete(repair)).toBe(false);
    expect(visitIsComplete({ ...repair, location: 'Ward 3' })).toBe(true);
  });

  it('sends nothing for what was left empty, and no ID number without its kind', () => {
    expect(toVisitRequest({ ...emptyVisit, visitorName: ' Test Visitor ', idProofNumber: 'ABC1234' })).toMatchObject({
      visitorName: 'Test Visitor',
      organisation: null,
      phone: null,
      idProofType: null,
      idProofNumber: null,
    });
  });

  it('names each kind of pass, and asks for the work of a repair until it is recorded', () => {
    expect(passKindLabel(MANAGEMENT_VISIT)).toBe('Management visitor');
    expect(passKindLabel(REPAIR_VISIT)).toBe('Repair work');
    expect(passKindLabel({ kind: 'Patient', isAttendant: true })).toBe('Attendant');
    expect(canRecordRepair(REPAIR_VISIT)).toBe(true);
    expect(canRecordRepair({ kind: 'Repair', status: 'CheckedOut' })).toBe(false);
    expect(canRecordRepair(MANAGEMENT_VISIT)).toBe(false);
  });
});

describe('the visitor register', SCREEN_TESTS, () => {
  const rowOf = async (name: string) => (await screen.findByText(name, {}, SLOW)).closest('tr')!;

  it('shows whom a visitor came to meet, and what a repair is and where', async () => {
    fakeServer(ANSWERS);
    openScreen('/front-office/visitors');

    const meeting = await rowOf(MANAGEMENT_VISIT.visitorName);
    expect(within(meeting).getByText('Management visitor, Example Medical Supplies')).toBeInTheDocument();
    expect(within(meeting).getByText('Managing director')).toBeInTheDocument();
    expect(within(meeting).getByRole('button', { name: 'Check out' })).toBeInTheDocument();

    const repair = await rowOf(REPAIR_VISIT.visitorName);
    expect(within(repair).getByText('AC not cooling, Ward 3')).toBeInTheDocument();
    expect(within(repair).queryByRole('button', { name: 'Check out' })).not.toBeInTheDocument();
    expect(within(repair).getByRole('button', { name: 'Work done' })).toBeInTheDocument();
  });

  it('asks the server for one kind, and for days only with the closed passes', async () => {
    const server = fakeServer(ANSWERS);
    const user = userEvent.setup();
    openScreen('/front-office/visitors');
    const asked = () =>
      server.requests.filter((r) => r.url.pathname === '/api/v1/front-office/visitor-passes').at(-1)?.url.searchParams;

    await user.selectOptions(await screen.findByRole('combobox', { name: 'Kind' }, SLOW), 'Repair');
    await waitFor(() => expect(asked()?.get('kind')).toBe('Repair'));
    expect(screen.queryByLabelText('Came in from')).not.toBeInTheDocument();

    await user.click(screen.getByRole('switch', { name: 'Active passes only' }));
    await user.type(await screen.findByLabelText('Came in from'), '2026-12-01');
    await waitFor(() => expect(asked()?.get('from')).toBe('2026-12-01'));
    expect(asked()?.get('activeOnly')).toBe('false');
  });

  it('records a repair visit', async () => {
    const server = fakeServer({
      ...ANSWERS,
      [`POST ${VISITS}`]: { id: 'new', passNumber: 'VP2600350', validUntil: '2026-12-26T18:00:00Z' },
    });
    const user = userEvent.setup();
    openScreen('/front-office/visitors');
    await user.click(await screen.findByRole('button', { name: 'Management or repair visit' }, SLOW));

    const dialog = await screen.findByRole('dialog', { name: 'Record a management or repair visit' }, SLOW);
    expect(within(dialog).getByRole('textbox', { name: /^Came to meet/ })).toBeInTheDocument();
    await user.click(within(dialog).getByRole('radio', { name: 'Repair work' }));
    const save = within(dialog).getByRole('button', { name: 'Save and print' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Visitor name/ }), 'Test Plumber');
    await user.type(within(dialog).getByRole('textbox', { name: /^What needs repair/ }), 'Leaking tap');
    expect(save).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /^Place of work/ }), 'Ward 2');
    await user.click(save);

    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(true), SLOW);
    expect(server.requests.find((r) => r.method === 'POST' && r.url.pathname === VISITS)?.body).toMatchObject({
      kind: 'Repair',
      visitorName: 'Test Plumber',
      purpose: 'Leaking tap',
      location: 'Ward 2',
      personToMeet: null,
      validHours: 8,
    });
  });

  it('checks a repair person out with what they did and whether it is finished', async () => {
    const server = fakeServer({ ...ANSWERS, [`POST ${REPAIR_DONE}`]: null });
    const user = userEvent.setup();
    openScreen('/front-office/visitors');
    await user.click(within(await rowOf(REPAIR_VISIT.visitorName)).getByRole('button', { name: 'Work done' }));

    const dialog = await screen.findByRole('dialog', { name: /Work done by/ }, SLOW);
    const save = within(dialog).getByRole('button', { name: 'Save and check out' });
    await user.type(within(dialog).getByRole('textbox', { name: /^What was done/ }), 'Gas refilled');
    expect(save).toBeDisabled();
    await user.click(within(dialog).getByRole('radio', { name: /someone has to come again/ }));
    await user.click(save);

    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'POST' && r.url.pathname === REPAIR_DONE)?.body).toEqual({
          workDone: 'Gas refilled',
          finished: false,
        }),
      SLOW,
    );
  });

  it('shows everything recorded about a visit', async () => {
    fakeServer(ANSWERS);
    const user = userEvent.setup();
    openScreen('/front-office/visitors');
    await user.click(within(await rowOf(MANAGEMENT_VISIT.visitorName)).getByRole('button', { name: 'Visit details' }));

    const dialog = await screen.findByRole('dialog', { name: /Management visitor, VP2600342/ }, SLOW);
    expect(within(dialog).getByText('Company ID, ending 0417')).toBeInTheDocument();
    expect(within(dialog).getByText('Rate contract for next year')).toBeInTheDocument();
    expect(within(dialog).queryByText('Work finished')).not.toBeInTheDocument();
  });
});
