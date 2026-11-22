import type * as Core from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { ResultSheet, ResultSheetLine, VerificationOutcome, WorklistItem } from './api';

// A tube whose number may have been mistyped, on the sample's own result sheet: every result waiting on the tube shows the
// notice (a value HC360 calculated from the analyser's too), and verifying sends the ids of the results whose notice the
// sheet showed, so the server can refuse any noticed result the pathologist did not see. Each result goes with the version
// the sheet showed (L5), so the server verifies only the value on screen.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000d${suffix}`;
const SAMPLE = id('001');
const PROTEIN = id('011');
const ALBUMIN = id('012');
const GLOBULIN = id('013');
const NOTICE = 'Sent for a tube numbered before the check digit: check the name on the analyser against the label.';

const line = (
  overrides: Partial<ResultSheetLine> & Pick<ResultSheetLine, 'resultId' | 'testCode' | 'testName' | 'displayOrder'>,
): ResultSheetLine => ({
  labOrderItemId: id('021'),
  orderedTest: 'Liver function',
  labTestId: id(`1${overrides.resultId.slice(-2)}`),
  groupName: null,
  resultType: 'Numeric',
  status: 'Entered',
  value: '7.0',
  unit: 'g/dL',
  decimals: 1,
  options: [],
  flag: 'Normal',
  isCritical: false,
  referenceText: '6.0 - 8.3',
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
  enteredAt: '2026-11-02T04:10:00Z',
  verifiedAt: null,
  hasCriticalCall: false,
  version: 1,
  ...overrides,
});

const SHEET: ResultSheet = {
  sampleId: SAMPLE,
  barcode: '9500000123',
  sampleStatus: 'InProcess',
  labOrderId: id('041'),
  accessionNumber: 'NHLB260000612',
  patientId: id('051'),
  uhid: 'NH-UH-2600612',
  patientName: 'Selvi R',
  ageSex: '34 Y / F',
  clinicalNotes: null,
  lines: [
    // The analyser's own result carries the notice; the calculated one carries only its formula, yet its tube is noticed.
    line({
      resultId: PROTEIN,
      testCode: 'TP',
      testName: 'Total protein',
      displayOrder: 1,
      instrumentCode: 'EM360',
      heldReasons: [NOTICE],
      tubeNumberNotice: true,
      version: 30,
    }),
    line({
      resultId: ALBUMIN,
      testCode: 'ALB',
      testName: 'Albumin',
      displayOrder: 2,
      value: '4.0',
      tubeNumberNotice: true,
      version: 31,
    }),
    line({
      resultId: GLOBULIN,
      testCode: 'GLOB',
      testName: 'Globulin',
      displayOrder: 3,
      value: '3.0',
      isCalculated: true,
      heldReasons: ['Total protein - Albumin = 7.0 - 4.0'],
      tubeNumberNotice: true,
      version: 32,
    }),
  ],
};

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  const outcome: VerificationOutcome = { verified: 3, criticalCallsRecorded: 0, qcOverrides: 0, releasedItemIds: [] };
  server = fakeServer({
    [`GET /api/v1/lab/samples/${SAMPLE}/results`]: SHEET,
    'POST /api/v1/lab/results/verify': outcome,
    'GET /api/v1/lab/worklist': paged<WorklistItem>([]),
    'GET /api/v1/lab/qc/status': [],
    'GET /api/v1/lab/unmatched-results': paged([]),
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('tube number notice on the result sheet', SCREEN_TESTS, () => {
  it('shows the notice on every result of the tube, the calculated one too, and acknowledges exactly those verified', async () => {
    const user = userEvent.setup();
    openScreen(`/lab/worklist?sampleId=${SAMPLE}`);

    await screen.findByRole('checkbox', { name: 'Select Total protein for verification' }, SLOW);
    expect(screen.getAllByText(/Tube number may be mistyped/)).toHaveLength(3);
    expect(screen.queryByText('Ready to verify')).not.toBeInTheDocument();

    await user.click(screen.getByRole('checkbox', { name: 'Select Albumin for verification' }));
    await user.click(screen.getByRole('checkbox', { name: 'Select Globulin for verification' }));
    await user.click(screen.getByRole('button', { name: /^Verify( and release)? \(2\)/ }));

    await waitFor(() =>
      expect(
        server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/lab/results/verify'),
      ).toHaveLength(1),
    );
    const body = server.requests.find((r) => r.path === '/api/v1/lab/results/verify')!.body as {
      results: { resultId: string; version: number }[];
      acknowledgedTubeNumberNoticeIds?: string[];
      acknowledgeTubeNumberNotice?: boolean;
      bulk?: boolean;
    };
    expect(body.results).toEqual([
      { resultId: ALBUMIN, version: 31 },
      { resultId: GLOBULIN, version: 32 },
    ]);
    expect(body.bulk).toBeUndefined();
    expect(body.acknowledgedTubeNumberNoticeIds).toEqual([ALBUMIN, GLOBULIN]);
    expect(body).not.toHaveProperty('acknowledgeTubeNumberNotice');
  });

  it('does not acknowledge a result whose notice the sheet did not show', async () => {
    const user = userEvent.setup();
    server = fakeServer({
      [`GET /api/v1/lab/samples/${SAMPLE}/results`]: {
        ...SHEET,
        lines: [
          { ...SHEET.lines[0]!, tubeNumberNotice: true },
          { ...SHEET.lines[1]!, tubeNumberNotice: false, heldReasons: [] },
        ],
      },
      'POST /api/v1/lab/results/verify': { verified: 2, criticalCallsRecorded: 0, qcOverrides: 0, releasedItemIds: [] },
      'GET /api/v1/lab/worklist': paged<WorklistItem>([]),
      'GET /api/v1/lab/qc/status': [],
      'GET /api/v1/lab/unmatched-results': paged([]),
    });
    openScreen(`/lab/worklist?sampleId=${SAMPLE}`);

    await user.click(await screen.findByRole('checkbox', { name: 'Select Total protein for verification' }, SLOW));
    await user.click(screen.getByRole('checkbox', { name: 'Select Albumin for verification' }));
    await user.click(screen.getByRole('button', { name: /^Verify( and release)? \(2\)/ }));

    await waitFor(() =>
      expect(
        server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/lab/results/verify'),
      ).toHaveLength(1),
    );
    const body = server.requests.find((r) => r.path === '/api/v1/lab/results/verify')!.body as {
      acknowledgedTubeNumberNoticeIds?: string[];
    };
    expect(body.acknowledgedTubeNumberNoticeIds).toEqual([PROTEIN]);
  });
});
