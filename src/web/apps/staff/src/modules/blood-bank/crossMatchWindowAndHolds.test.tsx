import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fromIstInput, toIstInput } from '@/modules/ot/shared/datetime';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { BloodRequestDetail, BloodUnitDto, CompatibleUnitDto, CrossMatchDto, TtiPanel } from './api';

// The cross-match window and the holds after a transfusion reaction, on the blood bank's screens with the shell, against a
// fake server. A cross-match stands 72 hours from when the patient's sample was drawn, as the server reckons it: the request
// screen shows its limit from the draw and never offers at the counter a cross-match the server no longer counts, however
// recent the bench test; the cross-match dialog warns when the sample is too old for a compatible result, and a grouped
// request takes a fresh sample ("Group another sample"). A unit held after a reaction to another unit of its donation is
// shown as on hold, is not issued at the counter, and an officer who investigates reactions releases the hold with a reason.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const REQUEST_ID = '0192a000-0000-7000-8000-00000000f101';
const REQUEST = `/api/v1/blood-bank/requests/${REQUEST_ID}`;
const PATIENT_ID = '0192a000-0000-7000-8000-00000000f201';
const SANTOSH = '0192a000-0000-7000-8000-00000000f301';
const PRIYA = '0192a000-0000-7000-8000-00000000f302';
const UNIT_ID = '0192a000-0000-7000-8000-00000000f401';
const UNIT_NUMBER = 'NHBB26000377-PR';
const UNIT = `/api/v1/blood-bank/units/by-number/${UNIT_NUMBER}`;
const HOUR = 3_600_000;
const MINUTE = 60_000;
/** An instant `offset` milliseconds from now, to the minute, as tubes are labelled. */
const at = (offset: number) => new Date(Math.floor(Date.now() / MINUTE) * MINUTE + offset).toISOString();

const CLEAR: TtiPanel = {
  hiv: 'NonReactive',
  hbsAg: 'NonReactive',
  hcv: 'NonReactive',
  syphilis: 'NonReactive',
  malaria: 'NonReactive',
};

/** A compatible cross-match benched an hour ago on a sample drawn `drawnHoursAgo` hours ago, as the server reports it. */
const crossMatch = (drawnHoursAgo: number): CrossMatchDto => {
  const drawn = at(-drawnHoursAgo * HOUR);
  const validUntil = new Date(Date.parse(drawn) + 72 * HOUR).toISOString();
  return {
    id: '0192a000-0000-7000-8000-00000000f501',
    componentId: UNIT_ID,
    unitNumber: UNIT_NUMBER,
    method: 'GelCard',
    result: 'Compatible',
    performedAt: at(-HOUR),
    performedByUserId: PRIYA,
    performedByName: 'Priya Nair',
    remarks: null,
    isValid: Date.parse(validUntil) > Date.now(),
    chargeStatus: 'Posted',
    sampleDrawnAt: drawn,
    validUntil,
  };
};

const request = (more: Partial<BloodRequestDetail> = {}): BloodRequestDetail => ({
  id: REQUEST_ID,
  requestNumber: 'BR26-00519',
  patientId: PATIENT_ID,
  uhid: 'NH26000789',
  patientName: 'Selvi Murugan',
  admissionId: null,
  visitId: null,
  orderItemId: null,
  componentType: 'PRBC',
  unitsRequested: 1,
  unitsReserved: 1,
  unitsIssued: 0,
  urgency: 'Routine',
  indication: 'Symptomatic anaemia, Hb 6.4 g/dL',
  requiredBy: null,
  requestedByName: 'Dr. Meera Iyer',
  haemoglobinGdl: 6.4,
  plateletCount: null,
  patientBloodGroup: 'OPositive',
  groupedAt: at(-70 * HOUR),
  groupedByUserId: SANTOSH,
  groupedByName: 'Santosh Gaikwad',
  earlierGroup: null,
  firstSampleGroup: null,
  regroupedAt: null,
  groupingHeld: false,
  sampleDrawnAt: at(-74 * HOUR),
  sampleDrawnBy: 'Sr. Kavya Menon',
  sampleReceivedAt: at(-73 * HOUR),
  firstSampleDrawnAt: null,
  firstSampleDrawnBy: null,
  previousSampleDrawnAt: null,
  previousSampleDrawnBy: null,
  previousSampleReceivedAt: null,
  sampleReplacedAt: null,
  crossMatchDrawnAt: at(-74 * HOUR),
  secondSampleRequired: false,
  awaitingSecondSample: false,
  disagreeingSampleGroup: null,
  disagreeingSampleAt: null,
  disagreeingSampleDrawnAt: null,
  disagreeingSampleDrawnBy: null,
  disagreeingSampleRequestNumber: null,
  singleSampleOverrideBy: null,
  singleSampleOverrideByUserId: null,
  singleSampleOverrideAt: null,
  singleSampleOverrideReason: null,
  emergencyReleaseAuthorisedBy: null,
  emergencyReleaseByUserId: null,
  emergencyReleaseAt: null,
  emergencyReleaseReason: null,
  separateVerifier: true,
  status: 'Ready',
  cancelReason: null,
  crossMatches: [crossMatch(74)],
  issues: [],
  version: 4,
  ...more,
});

const unit = (more: Partial<BloodUnitDto> = {}): BloodUnitDto => ({
  id: UNIT_ID,
  unitNumber: UNIT_NUMBER,
  donationId: '0192a000-0000-7000-8000-00000000f601',
  componentType: 'PRBC',
  bloodGroup: 'OPositive',
  volumeMl: 280,
  collectedAt: at(-5 * 24 * HOUR),
  expiresAt: at(30 * 24 * HOUR),
  status: 'Reserved',
  tti: CLEAR,
  storageLocation: 'Refrigerator 2, shelf B',
  reservedForRequestId: REQUEST_ID,
  issuedAt: null,
  discardReason: null,
  isExpired: false,
  awaitingVerification: false,
  isOnHold: false,
  holdReason: null,
  holdReactionId: null,
  ...more,
});

const HELD = unit({
  status: 'Available',
  reservedForRequestId: null,
  isOnHold: true,
  holdReason: 'Reaction (Severe) reported to unit NHBB26000377-FF of the same donation',
  holdReactionId: '0192a000-0000-7000-8000-00000000f701',
});

const BLOOD_BANK = [
  'bloodbank.read',
  'bloodbank.donors.manage',
  'bloodbank.inventory.manage',
  'bloodbank.requests.create',
  'bloodbank.crossmatch.perform',
  'bloodbank.units.issue',
  'bloodbank.reactions.report',
];

/** A blood bank officer: no practitioner record; `investigates` holds bloodbank.reactions.investigate. */
const officer = (id: string, displayName: string, investigates: boolean): Core.AuthUser => ({
  ...STAFF_USER,
  id,
  displayName,
  roles: ['BloodBankOfficer'],
  practitionerId: null,
  permissions: investigates ? [...BLOOD_BANK, 'bloodbank.reactions.investigate'] : BLOOD_BANK,
});

const SANTOSH_USER = officer(SANTOSH, 'Santosh Gaikwad', true);

const answers = (detail: BloodRequestDetail, compatible: CompatibleUnitDto[] = []) => ({
  [`GET ${REQUEST}`]: detail,
  [`GET ${REQUEST}/compatible-units`]: compatible,
  [`GET /api/v1/patients/${PATIENT_ID}`]: { id: PATIENT_ID, uhid: 'NH26000789', fullName: 'Selvi Murugan' },
  [`GET /api/v1/patients/${PATIENT_ID}/payer`]: { current: null },
  [`GET /api/v1/emr/patients/${PATIENT_ID}/flags`]: { allergyStatus: 'NotRecorded', allergies: [], alerts: [] },
  'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
});

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Scans `number` at the counter, as the barcode reader types it and presses Enter. */
async function scan(user: ReturnType<typeof userEvent.setup>, number: string) {
  await user.type(await screen.findByRole('searchbox', { name: 'Unit number to issue' }, SLOW), `${number}{Enter}`);
}

describe('a cross-match stands 72 hours from when the sample was drawn', SCREEN_TESTS, () => {
  it('shows the server’s limit, and the counter does not take a cross-match benched an hour ago on a sample drawn 74 hours ago', async () => {
    server = fakeServer({ ...answers(request()), [`GET ${UNIT}`]: unit() });
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    const table = await screen.findByRole('table', { name: 'Cross-matches' }, SLOW);
    expect(within(table).getByText(/^Expired .*: repeat before issue$/)).toBeInTheDocument();
    expect(within(table).getByText(/More than 72 h since the sample was drawn · sample drawn/)).toBeInTheDocument();
    expect(screen.queryByText('Cross-matched and ready:')).not.toBeInTheDocument();

    await scan(user, UNIT_NUMBER);
    expect(await screen.findByText('Do not issue this unit')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Red cells can only be issued against a compatible cross-match, valid for 72 hours from when the sample was drawn.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Issue unit and print slip' })).toBeDisabled();
    await expectNoAxeViolations();
  });

  it('offers a cross-match still standing from the draw, with the hours left from the server’s limit', async () => {
    server = fakeServer(answers(request({ sampleDrawnAt: at(-70 * HOUR), crossMatches: [crossMatch(70)] })));
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    const table = await screen.findByRole('table', { name: 'Cross-matches' }, SLOW);
    expect(within(table).getByText(/^Until .* \(1 h left\)$/)).toBeInTheDocument();
    expect(within(table).getByText(/72 h from the draw · sample drawn/)).toBeInTheDocument();
    expect(screen.getByText('Cross-matched and ready:')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: UNIT_NUMBER })).toBeInTheDocument();
  });

  it('warns in the cross-match dialog that a sample drawn more than 72 hours ago takes no compatible result', async () => {
    const compatible: CompatibleUnitDto = {
      id: UNIT_ID,
      unitNumber: UNIT_NUMBER,
      bloodGroup: 'OPositive',
      volumeMl: 280,
      expiresAt: at(30 * 24 * HOUR),
      reservedForThisRequest: true,
    };
    server = fakeServer(answers(request(), [compatible]));
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    await user.click(await screen.findByRole('button', { name: 'Cross-match again' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: new RegExp(`Cross-match unit ${UNIT_NUMBER}`) });
    expect(within(dialog).getByText('The sample is too old for a compatible result')).toBeInTheDocument();
    expect(within(dialog).getByText(/group it on this request \(Group\s+another sample\)/)).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('takes a fresh sample on a grouped request: not the request’s own sample again, and sent as another sample', async () => {
    const drawn = at(-74 * HOUR);
    server = fakeServer({ ...answers(request()), [`POST ${REQUEST}/grouping`]: null });
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    await user.click(await screen.findByRole('button', { name: 'Group another sample' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: /Group another sample/ });
    expect(
      within(dialog).getByText(/becomes the request’s sample, and cross-matches recorded after it count from its draw/),
    ).toBeInTheDocument();
    const save = within(dialog).getByRole('button', { name: 'Save group' });
    await user.selectOptions(within(dialog).getByLabelText(/group of the fresh sample/), 'OPositive');
    await user.type(within(dialog).getByLabelText(/Drawn by/), 'Sr. Asha Mathew');

    // The request's own sample again changes nothing.
    fireEvent.change(within(dialog).getByLabelText(/Drawn at/), { target: { value: toIstInput(drawn) } });
    expect(within(dialog).getByText(/the same sample grouped again changes nothing/)).toBeInTheDocument();
    expect(save).toBeDisabled();

    const fresh = toIstInput(at(-10 * MINUTE));
    fireEvent.change(within(dialog).getByLabelText(/Drawn at/), { target: { value: fresh } });
    expect(within(dialog).queryByText(/the same sample grouped again changes nothing/)).not.toBeInTheDocument();
    await expectNoAxeViolations();
    await user.click(save);

    await vi.waitFor(() => expect(server.requests.filter((r) => r.path === `${REQUEST}/grouping`)).toHaveLength(1));
    expect(server.requests.find((r) => r.path === `${REQUEST}/grouping`)?.body).toEqual({
      bloodGroup: 'OPositive',
      sampleDrawnAt: fromIstInput(fresh),
      sampleDrawnBy: 'Sr. Asha Mathew',
      newSample: false,
    });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('says which sample a fresh one replaced', async () => {
    server = fakeServer(
      answers(
        request({
          sampleDrawnAt: at(-10 * MINUTE),
          sampleDrawnBy: 'Sr. Asha Mathew',
          previousSampleDrawnAt: at(-74 * HOUR),
          previousSampleDrawnBy: 'Sr. Kavya Menon',
          previousSampleReceivedAt: at(-73 * HOUR),
          sampleReplacedAt: at(-5 * MINUTE),
          crossMatchDrawnAt: at(-10 * MINUTE),
        }),
      ),
    );
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    expect(
      await screen.findByText(/A fresh sample: it replaced the sample drawn .* by Sr\. Kavya Menon\./, {}, SLOW),
    ).toBeInTheDocument();
  });
});

describe('a unit on hold after a reaction to another unit of its donation', SCREEN_TESTS, () => {
  it('is not issued at the counter, which says why', async () => {
    server = fakeServer({ ...answers(request({ crossMatches: [] })), [`GET ${UNIT}`]: HELD });
    const user = userEvent.setup();
    openScreen(`/blood-bank/requests/${REQUEST_ID}`, SANTOSH_USER);

    await scan(user, UNIT_NUMBER);
    expect(await screen.findByText('Do not issue this unit')).toBeInTheDocument();
    expect(
      screen.getByText(
        'This unit is on hold: another unit of the same donation caused a transfusion reaction. It is not issued until a blood bank officer releases the hold.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('On hold (reaction)')).toBeInTheDocument();
    expect(
      screen.getByText(/Reaction \(Severe\) reported to unit NHBB26000377-FF of the same donation/),
    ).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('is shown on hold in the units list, and the officer who investigates reactions releases it with a reason', async () => {
    server = fakeServer({
      'GET /api/v1/blood-bank/units': paged([HELD]),
      [`POST /api/v1/blood-bank/units/${UNIT_ID}/release-hold`]: null,
    });
    const user = userEvent.setup();
    openScreen('/blood-bank/units', SANTOSH_USER);

    const table = await screen.findByRole('table', { name: 'Blood units' }, SLOW);
    expect(await within(table).findByText('On hold (reaction)', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText(/reported to unit NHBB26000377-FF of the same donation/)).toBeInTheDocument();
    await user.click(within(table).getByRole('button', { name: `Release the hold on ${UNIT_NUMBER}` }));

    const dialog = await screen.findByRole('alertdialog', { name: `Release the hold on unit ${UNIT_NUMBER}?` });
    const release = within(dialog).getByRole('button', { name: 'Release hold' });
    await user.type(within(dialog).getByRole('textbox', { name: /Clinical reason/ }), 'too short');
    expect(release).toBeDisabled();
    await user.type(
      within(dialog).getByRole('textbox', { name: /Clinical reason/ }),
      ': urticaria only, a recipient allergy',
    );
    await expectNoAxeViolations();
    await user.click(release);

    await vi.waitFor(() =>
      expect(server.requests.filter((r) => r.path === `/api/v1/blood-bank/units/${UNIT_ID}/release-hold`)).toHaveLength(
        1,
      ),
    );
    expect(server.requests.find((r) => r.path === `/api/v1/blood-bank/units/${UNIT_ID}/release-hold`)?.body).toEqual({
      reason: 'too short: urticaria only, a recipient allergy',
    });
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });

  it('is not offered for release to an officer who does not investigate reactions', async () => {
    server = fakeServer({ 'GET /api/v1/blood-bank/units': paged([HELD]) });
    openScreen('/blood-bank/units', officer(PRIYA, 'Priya Nair', false));

    const table = await screen.findByRole('table', { name: 'Blood units' }, SLOW);
    expect(await within(table).findByText('On hold (reaction)', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByRole('button', { name: `Print label for ${UNIT_NUMBER}` })).toBeInTheDocument();
    expect(within(table).queryByRole('button', { name: /Release the hold/ })).not.toBeInTheDocument();
  });
});
