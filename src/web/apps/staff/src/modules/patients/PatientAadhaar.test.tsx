import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, SCREEN_TESTS, stubBrowserApis } from '@/test/appScreen';
import type { FakeRequest } from '@/test/fakeApi';
import { AADHAAR_CONSENT_LABEL, AADHAAR_OPEN, AADHAAR_RECORD, openPath } from './aadhaar';
import { OpenAadhaarButton, PatientAadhaarLine } from './PatientAadhaar';

// The Aadhaar number at the OP, admission and lab desks. The numbers are made up. The server is a fake.

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
const held = vi.hoisted(() => new Set<string>());
vi.mock('@/lib/permissions', () => ({ usePermission: (permission: string) => held.has(permission) }));

const PATIENT_ID = '0192a000-0000-7000-8000-00000000d301';
const PATH = `/api/v1/patients/${PATIENT_ID}/aadhaar`;
const NUMBER = '2345 6789 0124';

function show(ui: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>{ui}</QueryClientProvider>
    </FluentProvider>,
  );
}

beforeEach(() => {
  stubBrowserApis();
  held.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.clearAllMocks();
});

describe("a patient's Aadhaar number at a desk", SCREEN_TESTS, () => {
  it('shows the last four digits of the one on record and asks for no other', async () => {
    held.add(AADHAAR_RECORD);
    fakeServer({ [`GET ${PATH}`]: { last4: '0124', inFull: true } });
    show(<PatientAadhaarLine patientId={PATIENT_ID} />);

    expect(await screen.findByText('XXXX XXXX 0124')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('adds one that is not on record, once the patient has agreed', async () => {
    held.add(AADHAAR_RECORD);
    const server = fakeServer({
      [`GET ${PATH}`]: { last4: null, inFull: false },
      [`POST ${PATH}`]: { last4: '0124', inFull: true },
    });
    const user = userEvent.setup();
    show(<PatientAadhaarLine patientId={PATIENT_ID} />);

    await user.click(await screen.findByRole('button', { name: 'Add Aadhaar' }));
    await user.type(await screen.findByRole('textbox', { name: 'Aadhaar number' }), NUMBER);
    expect(screen.getByRole('button', { name: 'Add' })).toBeDisabled();
    await user.click(screen.getByRole('checkbox', { name: AADHAAR_CONSENT_LABEL }));
    await user.click(screen.getByRole('button', { name: 'Add' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Aadhaar number added', 'XXXX XXXX 0124'));
    const post = server.requests.find((r: FakeRequest) => r.method === 'POST');
    expect(post?.body).toEqual({ aadhaarNumber: NUMBER, consent: true });
  });

  it('is only read by a desk that may not add one', async () => {
    fakeServer({ [`GET ${PATH}`]: { last4: null, inFull: false } });
    show(<PatientAadhaarLine patientId={PATIENT_ID} />);

    expect(await screen.findByText('Not on record')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('opens in full only for those who may, with a reason', async () => {
    const button = <OpenAadhaarButton path={openPath.patient(PATIENT_ID)} whose="Ravi Kumar" />;
    const first = show(button);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    first.unmount();

    held.add(AADHAAR_OPEN);
    const server = fakeServer({ [`POST ${PATH}/open`]: { number: NUMBER } });
    const user = userEvent.setup();
    show(button);
    await user.click(screen.getByRole('button', { name: 'Show in full' }));
    expect(await screen.findByRole('button', { name: 'Show the number' })).toBeDisabled();
    await user.type(screen.getByRole('textbox', { name: /^Why you need the full number/ }), 'Legal notice');
    await user.click(screen.getByRole('button', { name: 'Show the number' }));

    expect(await screen.findByText(NUMBER)).toBeInTheDocument();
    expect(server.requests.at(-1)?.body).toEqual({ reason: 'Legal notice' });
  });
});
