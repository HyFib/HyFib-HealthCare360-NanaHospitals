import type * as Core from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  FACILITY_ID,
  fakeServer,
  json,
  openScreen,
  paged,
  SCREEN_TESTS,
  SLOW,
  stubBrowserApis,
} from '@/test/appScreen';
import type { ResultSheet, ResultSheetLine, VerificationOutcome, VerifyResultsRequest, WorklistItem } from './api';

// L5: a verification signs off each result as the screen showed it. The result sheet sends each ticked result at the
// version it had when ticked, and the worklist's "Verify normal results" each result at the version of the plan it showed;
// the bulk dialog says it is a bulk verification, so the server verifies normal results only. The worklist is live: a
// result entered again after it was ticked, or planned, is unticked or left out, and named. When the server refuses (a
// result changed since, or one not normal), nothing is verified: the screen says so and reads the results again.

// The server's events, replaced: a test pushes what the lab's screens listen for, as the server would.
const live = vi.hoisted(() => {
  type Listener = (envelope: { topic: string; name: string; payload: unknown; at: string }) => void;
  const listeners = new Set<Listener>();
  return {
    listen(listener: Listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    push(topic: string, name: string, payload: unknown) {
      for (const listener of [...listeners]) {
        listener({ topic, name, payload, at: new Date().toISOString() });
      }
    },
  };
});

vi.mock('@hc360/core', async (importOriginal) => {
  const { useEffect } = await import('react');
  return {
    ...(await importOriginal<typeof Core>()),
    RealtimeProvider: ({ children }: { children: ReactNode }) => children,
    useRealtimeEvent: (
      topic: string | null | undefined,
      eventName: string | null,
      handler: (payload: unknown, envelope: Core.RealtimeEnvelope) => void,
    ) => {
      useEffect(
        () =>
          topic
            ? live.listen((envelope) => {
                if (envelope.topic === topic && (!eventName || envelope.name === eventName)) {
                  handler(envelope.payload, envelope);
                }
              })
            : undefined,
        [topic, eventName, handler],
      );
    },
  };
});

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000e${suffix}`;
const RAVI = id('001');
const SELVI = id('002');
const RAVI_K = id('011');
const RAVI_NA = id('012');
const SELVI_K = id('021');
const VERIFY = 'POST /api/v1/lab/results/verify';
const sheetPath = (sampleId: string) => `/api/v1/lab/samples/${sampleId}/results`;

const line = (
  overrides: Partial<ResultSheetLine> & Pick<ResultSheetLine, 'resultId' | 'testCode' | 'testName' | 'version'>,
): ResultSheetLine => ({
  labOrderItemId: id('031'),
  orderedTest: 'Electrolytes',
  labTestId: id(`1${overrides.resultId.slice(-2)}`),
  groupName: null,
  displayOrder: 1,
  resultType: 'Numeric',
  status: 'Entered',
  value: '4.2',
  unit: 'mmol/L',
  decimals: 1,
  options: [],
  flag: 'Normal',
  isCritical: false,
  referenceText: '3.5 - 5.1',
  previousValue: null,
  previousResultAt: null,
  deltaPercent: null,
  deltaExceeded: false,
  autoValidated: false,
  instrumentCode: null,
  instrumentUnit: null,
  instrumentFlags: null,
  instrumentStatus: null,
  instrumentComment: null,
  heldReasons: [],
  method: null,
  remarks: null,
  organism: null,
  colonyCount: null,
  susceptibilities: [],
  enteredAt: '2026-11-21T04:10:00Z',
  verifiedAt: null,
  hasCriticalCall: false,
  ...overrides,
});

const sheet = (sampleId: string, patientName: string, barcode: string, lines: ResultSheetLine[]): ResultSheet => ({
  sampleId,
  barcode,
  sampleStatus: 'InProcess',
  labOrderId: id(`4${sampleId.slice(-2)}`),
  accessionNumber: `NHLB2600${barcode.slice(-5)}`,
  patientId: id(`5${sampleId.slice(-2)}`),
  uhid: `NH-UH-26${barcode.slice(-5)}`,
  patientName,
  ageSex: '40 Y / M',
  clinicalNotes: null,
  lines,
});

const RAVI_SHEET = sheet(RAVI, 'Ravi Kumar', '1000012342', [
  line({ resultId: RAVI_K, testCode: 'K', testName: 'Potassium', version: 41 }),
  line({
    resultId: RAVI_NA,
    testCode: 'NA',
    testName: 'Sodium',
    displayOrder: 2,
    value: '148',
    flag: 'High',
    version: 42,
  }),
]);
const SELVI_SHEET = sheet(SELVI, 'Selvi R', '1000012350', [
  line({ resultId: SELVI_K, testCode: 'K', testName: 'Potassium', value: '3.9', version: 43 }),
]);

const tube = (of: ResultSheet, entered: number): WorklistItem => ({
  sampleId: of.sampleId,
  barcode: of.barcode,
  labOrderId: of.labOrderId,
  accessionNumber: of.accessionNumber,
  patientId: of.patientId,
  uhid: of.uhid,
  patientName: of.patientName,
  age: '40Y',
  gender: 'Male',
  patientClass: 'OutPatient',
  priority: 'Routine',
  section: 'Biochemistry',
  status: 'InProcess',
  receivedAt: null,
  pending: 0,
  entered,
  verified: 0,
  critical: 0,
  tests: ['Electrolytes'],
});

const outcome: VerificationOutcome = { verified: 2, criticalCallsRecorded: 0, qcOverrides: 0, releasedItemIds: [] };

/** The server's refusal of a verification, as it sends it. */
const refusal = (
  status: number,
  code: string,
  detail: string,
  results: { id: string; testName: string; reasons?: string[] }[],
) =>
  json(
    { title: status === 409 ? 'Conflict' : 'Cannot complete this action', status, detail, code, data: { results } },
    status,
  );

let server: ReturnType<typeof fakeServer>;
/** The sheets as the server holds them now: a test enters a result again by changing one. */
let held: Record<string, ResultSheet>;

function answer(verify: unknown) {
  held = { [RAVI]: RAVI_SHEET, [SELVI]: SELVI_SHEET };
  server = fakeServer({
    'GET /api/v1/lab/worklist': paged<WorklistItem>([tube(RAVI_SHEET, 2), tube(SELVI_SHEET, 1)]),
    [`GET ${sheetPath(RAVI)}`]: () => held[RAVI],
    [`GET ${sheetPath(SELVI)}`]: () => held[SELVI],
    [VERIFY]: verify,
    'GET /api/v1/lab/qc/status': [],
    'GET /api/v1/lab/unmatched-results': paged([]),
  });
}

/**
 * The result is entered again on the server (an analyser resends it, or the bench corrects it), and the server tells the
 * lab's screens, which read the sheet again.
 */
function enterAgain(sampleId: string, resultId: string, changes: Partial<ResultSheetLine>) {
  const sheet = held[sampleId]!;
  held[sampleId] = {
    ...sheet,
    lines: sheet.lines.map((l) => (l.resultId === resultId ? { ...l, ...changes } : l)),
  };
  live.push(`lab:${FACILITY_ID}`, 'lab.results.entered', { orderIds: [sheet.labOrderId] });
}

const verifyRequests = () =>
  server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/lab/results/verify');
const sheetReads = (sampleId: string) =>
  server.requests.filter((r) => r.method === 'GET' && r.path === sheetPath(sampleId)).length;

/** The pathologist ticks both tubes on the worklist and opens "Verify normal results". */
async function openBulkDialog(user: ReturnType<typeof userEvent.setup>) {
  openScreen('/lab/worklist');
  await user.click(await screen.findByRole('checkbox', { name: 'Select Ravi Kumar for bulk verification' }, SLOW));
  await user.click(screen.getByRole('checkbox', { name: 'Select Selvi R for bulk verification' }));
  await user.click(screen.getByRole('button', { name: 'Verify normal results (2 samples)' }));
  const dialog = await screen.findByRole('dialog', {}, SLOW);
  expect(
    await within(dialog).findByText('2 normal results on 2 samples will be verified.', {}, SLOW),
  ).toBeInTheDocument();
  return dialog;
}

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  vi.clearAllMocks();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('verifying the results as they were shown', SCREEN_TESTS, () => {
  it('sends the normal results in bulk, each with the version the dialog read, as a bulk verification', async () => {
    const user = userEvent.setup();
    answer(outcome);
    const dialog = await openBulkDialog(user);

    await user.click(within(dialog).getByRole('button', { name: 'Verify 2 results' }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    expect(verifyRequests()[0]!.body as VerifyResultsRequest).toEqual({
      results: [
        { resultId: RAVI_K, version: 41 },
        { resultId: SELVI_K, version: 43 },
      ],
      qcOverrideReason: null,
      criticalCall: null,
      release: true,
      bulk: true,
    });
  });

  it('says which results the server would not verify in bulk, verifies nothing and reads the samples again', async () => {
    const user = userEvent.setup();
    const detail =
      'Only normal results are verified in bulk, so nothing was verified. Open each sample’s results to verify these: Potassium 3.9 mmol/L on tube 1000012350 (with remarks).';
    answer(() =>
      refusal(422, 'lab.bulk_not_normal', detail, [{ id: SELVI_K, testName: 'Potassium', reasons: ['with remarks'] }]),
    );
    const dialog = await openBulkDialog(user);
    const readBefore = sheetReads(SELVI);

    await user.click(within(dialog).getByRole('button', { name: 'Verify 2 results' }));

    expect(await within(dialog).findByText(detail)).toBeInTheDocument();
    await waitFor(() => expect(sheetReads(SELVI)).toBeGreaterThan(readBefore));
    expect(notify.success).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('on the result sheet, sends each result with its version, and a refusal for a changed one reads the sheet again', async () => {
    const user = userEvent.setup();
    const detail =
      'Potassium on tube 1000012342 changed since the results were opened, so nothing was verified. Open the results again and look at them as they are now before verifying.';
    answer(() => refusal(409, 'lab.result_changed', detail, [{ id: RAVI_K, testName: 'Potassium' }]));
    openScreen(`/lab/worklist?sampleId=${RAVI}`);

    const potassium = await screen.findByRole('checkbox', { name: 'Select Potassium for verification' }, SLOW);
    await user.click(potassium);
    await user.click(screen.getByRole('checkbox', { name: 'Select Sodium for verification' }));
    const readBefore = sheetReads(RAVI);
    await user.click(screen.getByRole('button', { name: /^Verify( and release)? \(2\)/ }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    const body = verifyRequests()[0]!.body as VerifyResultsRequest;
    expect(body.results).toEqual([
      { resultId: RAVI_K, version: 41 },
      { resultId: RAVI_NA, version: 42 },
    ]);
    expect(body.bulk).toBeUndefined();

    await waitFor(() => expect(notify.warning).toHaveBeenCalledWith('Results changed since you opened them', detail));
    await waitFor(() => expect(sheetReads(RAVI)).toBeGreaterThan(readBefore));
    // The changed result is to be looked at again before it is chosen; the one that did not change stays chosen.
    expect(screen.getByRole('checkbox', { name: 'Select Potassium for verification' })).not.toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Select Sodium for verification' })).toBeChecked();
    expect(notify.error).not.toHaveBeenCalled();
  });

  it('on the result sheet, unticks a result entered again after it was ticked, says so, and verifies only the rest', async () => {
    const user = userEvent.setup();
    answer(outcome);
    openScreen(`/lab/worklist?sampleId=${RAVI}`);

    // "Select normal results" ticks the potassium, 4.2; the pathologist looks at the high sodium and ticks it too.
    await user.click(await screen.findByRole('button', { name: 'Select normal results (1)' }, SLOW));
    await user.click(screen.getByRole('checkbox', { name: 'Select Sodium for verification' }));
    expect(screen.getByRole('checkbox', { name: 'Select Potassium for verification' })).toBeChecked();

    // The analyser sends the potassium again: 5.9, high. The sheet shows it, and the tick for 4.2 does not carry over.
    enterAgain(RAVI, RAVI_K, { value: '5.9', flag: 'High', version: 99 });

    await waitFor(
      () => expect(screen.getByRole('checkbox', { name: 'Select Potassium for verification' })).not.toBeChecked(),
      SLOW,
    );
    expect(screen.getByText(/^Potassium is no longer selected\./)).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Select Sodium for verification' })).toBeChecked();

    await user.click(screen.getByRole('button', { name: /^Verify( and release)? \(1\)/ }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    expect((verifyRequests()[0]!.body as VerifyResultsRequest).results).toEqual([{ resultId: RAVI_NA, version: 42 }]);
  });

  it('on the result sheet, a result ticked again after it changed is verified at the version now shown', async () => {
    const user = userEvent.setup();
    answer(outcome);
    openScreen(`/lab/worklist?sampleId=${RAVI}`);
    const potassium = await screen.findByRole('checkbox', { name: 'Select Potassium for verification' }, SLOW);
    await user.click(potassium);

    enterAgain(RAVI, RAVI_K, { value: '4.4', version: 77 });
    await waitFor(
      () => expect(screen.getByRole('checkbox', { name: 'Select Potassium for verification' })).not.toBeChecked(),
      SLOW,
    );

    // Looked at again, and ticked: the warning goes, and the potassium is verified as it is now.
    await user.click(screen.getByRole('checkbox', { name: 'Select Potassium for verification' }));
    expect(screen.queryByText(/is no longer selected/)).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /^Verify( and release)? \(1\)/ }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    expect((verifyRequests()[0]!.body as VerifyResultsRequest).results).toEqual([{ resultId: RAVI_K, version: 77 }]);
  });

  it('leaves out of a bulk verification a result entered again after the dialog showed its plan, and says so', async () => {
    const user = userEvent.setup();
    answer(outcome);
    const dialog = await openBulkDialog(user);

    // The analyser sends Selvi's potassium again (4.0, still normal): the plan the dialog showed had it at another value.
    enterAgain(SELVI, SELVI_K, { value: '4.0', version: 99 });

    expect(
      await within(dialog).findByText(/^Potassium on tube 1000012350: left out of this verification\./, {}, SLOW),
    ).toBeInTheDocument();
    expect(within(dialog).getByText('1 normal result on 1 sample will be verified.')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Verify 1 result' }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    expect(verifyRequests()[0]!.body as VerifyResultsRequest).toMatchObject({
      results: [{ resultId: RAVI_K, version: 41 }],
      bulk: true,
    });
  });

  it('plans a bulk verification from the samples as they are now, not from a copy kept from earlier', async () => {
    const user = userEvent.setup();
    answer(outcome);
    openScreen(`/lab/worklist?sampleId=${RAVI}`);
    await screen.findByRole('checkbox', { name: 'Select Potassium for verification' }, SLOW);

    // Ravi's potassium is entered again on the server (4.3, normal) while the screen still holds the sheet it read; reading
    // it again takes a moment.
    held[RAVI] = {
      ...RAVI_SHEET,
      lines: RAVI_SHEET.lines.map((l) => (l.resultId === RAVI_K ? { ...l, value: '4.3', version: 98 } : l)),
    };
    const answerNow = server.fetch;
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(input instanceof Request ? input.url : String(input), 'https://hc360.test');
      if (url.pathname === sheetPath(RAVI)) {
        await new Promise((resolve) => setTimeout(resolve, 500));
      }
      return answerNow(input, init);
    });
    await user.click(screen.getByRole('checkbox', { name: 'Select Ravi Kumar for bulk verification' }));
    await user.click(screen.getByRole('checkbox', { name: 'Select Selvi R for bulk verification' }));
    await user.click(screen.getByRole('button', { name: 'Verify normal results (2 samples)' }));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(
      await within(dialog).findByText('2 normal results on 2 samples will be verified.', {}, SLOW),
    ).toBeInTheDocument();
    expect(within(dialog).queryByText(/left out of this verification/)).not.toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Verify 2 results' }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(1));
    expect((verifyRequests()[0]!.body as VerifyResultsRequest).results).toEqual([
      { resultId: RAVI_K, version: 98 },
      { resultId: SELVI_K, version: 43 },
    ]);
  });

  it('after the server refuses a result in bulk, verifies the rest without it', async () => {
    const user = userEvent.setup();
    const detail =
      'Only normal results are verified in bulk, so nothing was verified. Open each sample’s results to verify these: Potassium 3.9 mmol/L on tube 1000012350 (the doctor was told another value).';
    let refusals = 0;
    answer(() =>
      refusals++ === 0
        ? refusal(422, 'lab.bulk_not_normal', detail, [
            { id: SELVI_K, testName: 'Potassium', reasons: ['the doctor was told another value'] },
          ])
        : outcome,
    );
    const dialog = await openBulkDialog(user);

    await user.click(within(dialog).getByRole('button', { name: 'Verify 2 results' }));
    expect(await within(dialog).findByText(detail)).toBeInTheDocument();
    await user.click(await within(dialog).findByRole('button', { name: 'Verify 1 result' }));

    await waitFor(() => expect(verifyRequests()).toHaveLength(2));
    expect((verifyRequests()[1]!.body as VerifyResultsRequest).results).toEqual([{ resultId: RAVI_K, version: 41 }]);
  });
});
