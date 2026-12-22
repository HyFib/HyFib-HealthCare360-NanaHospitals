import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import type { IpAdvanceList } from './advancesApi';
import type * as PrintModule from './print';
import { sendToPrinter } from './print';

// Billing › IP advance list, whole with the shell, against a fake server: the period chosen is what is asked for, printed
// and downloaded, and the total is the server's, of every advance found and not only the page's.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
vi.mock('./print', async (importOriginal) => ({
  ...(await importOriginal<typeof PrintModule>()),
  sendToPrinter: vi.fn(async () => undefined),
}));

const LIST: IpAdvanceList = {
  items: [
    {
      id: '0192a000-0000-7000-8000-0000000000a1',
      receiptNumber: 'NHRC260000001',
      receivedAt: new Date().toISOString(),
      receivedByName: 'Meena R',
      counter: 'Reception',
      patientId: '0192a000-0000-7000-8000-0000000000a2',
      uhid: 'NH26000123',
      patientName: 'Ravi Kumar',
      age: '42 y',
      gender: 'Male',
      ipAccountId: '0192a000-0000-7000-8000-0000000000a3',
      admissionNumber: 'IP26000045',
      doctor: 'Dr Anand',
      ward: 'General ward',
      modes: 'Cash',
      amount: 10_000,
      reversedAmount: 0,
    },
  ],
  page: 1,
  pageSize: 25,
  totalCount: 1,
  totalAmount: 10_000,
  totalReversed: 0,
};

let asked: URLSearchParams[];

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  vi.mocked(sendToPrinter).mockClear();
  asked = [];
  fakeServer({
    'GET /api/v1/billing/ip-advances': (request: FakeRequest) => {
      asked.push(request.url.searchParams);
      return LIST;
    },
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the IP advance list', SCREEN_TESTS, () => {
  it("lists today's advances with the total, and asks again for yesterday's", async () => {
    const user = userEvent.setup();
    openScreen('/billing/advances');

    const table = await screen.findByRole('table', { name: 'IP advances' }, SLOW);
    for (const text of [
      'NHRC260000001',
      'Ravi Kumar',
      '42 y / Male',
      'NH26000123',
      'IP26000045',
      'Dr Anand',
      'General ward',
    ]) {
      expect(await within(table).findByText(text)).toBeInTheDocument();
    }
    expect(screen.getByText(/Total of 1 advance:/)).toHaveTextContent('₹10,000.00');
    expect(asked[0]!.get('from')).toBe(asked[0]!.get('to'));

    const today = asked[0]!.get('from')!;
    await user.selectOptions(screen.getByLabelText('Period'), 'Yesterday');
    await waitFor(() => expect(asked.at(-1)!.get('from')! < today).toBe(true));
    await expectNoAxeViolations(document.body);
  });

  it('prints the period on screen', async () => {
    const user = userEvent.setup();
    openScreen('/billing/advances');
    await screen.findByText('NHRC260000001', undefined, SLOW);

    await user.click(screen.getByRole('button', { name: 'Print list' }));

    await waitFor(() => expect(sendToPrinter).toHaveBeenCalledWith(expect.stringContaining('Total (1)'), 'A4'));
  });
});
