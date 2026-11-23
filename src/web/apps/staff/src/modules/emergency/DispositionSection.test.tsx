import { FluentProvider } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { hc360LightTheme } from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import type * as Router from '@tanstack/react-router';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { isoToLocal } from '@/modules/quality/downtimeApi';
import { isApprovalRequest, type EmergencyCase, type ErDeathCertificate, type Mlc } from './api';
import { DispositionSection } from './DispositionSection';

// The ER case's disposition (wave 3): a death goes with its declared time and closes at once only with the death
// certificate a second doctor confirmed; a medico-legal death pending the post-mortem, any other death through the
// emergency override, and an abscondence are asked for, for a second person to approve; a medico-legal case sends the
// police intimation unless the MLC register records it; and the case shows when its closing waits for approval.

const get = vi.hoisted(() => vi.fn());
const post = vi.hoisted(() => vi.fn());
const put = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { get, post, put } }));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
vi.mock('@tanstack/react-router', async (importOriginal) => ({
  ...(await importOriginal<typeof Router>()),
  useNavigate: () => vi.fn(),
}));

const DISPOSITION = '/api/v1/emergency/cases/c1/disposition';

const CASE: EmergencyCase = {
  id: 'c1',
  visitId: 'v1',
  patientId: 'p1',
  patientName: 'Senthil Kumar',
  uhid: 'NH26000201',
  gender: 'Male',
  ageYears: 34,
  arrivedAt: '2026-11-21T04:00:00Z',
  arrivalMode: 'GovernmentAmbulance',
  level: 1,
  triagedAt: '2026-11-21T04:02:00Z',
  doctorSeenAt: '2026-11-21T04:03:00Z',
  doctorName: 'Dr. Meera Iyer',
  disposition: null,
  disposedAt: null,
  disposedByName: null,
  dispositionNotes: null,
  referredTo: null,
  triages: [],
  mlc: null,
  version: 7,
  isMlc: false,
  pendingDisposition: null,
  deathCertificate: null,
};

const MLC = {
  id: 'm1',
  number: 'NHMLC2600012',
  policeStation: 'Adyar',
  intimatedAt: null,
  receivedBy: null,
  version: 2,
} as Mlc;

const ASKED = {
  id: 'a1',
  kind: 'clinical.er_death_pending_postmortem',
  summary: 'Emergency case: close as died',
  canDecide: false,
};

/** The time of death on the certificate, and the one the doctor declares (ten minutes after the arrival at 04:00 UTC). */
const DIED_AT = '2026-11-21T04:10:00Z';

/** The police told at 04:25 UTC, after the patient arrived. */
const TOLD_AT = '2026-11-21T04:25:00Z';

const CERTIFICATE: ErDeathCertificate = {
  id: 'd1',
  serialNumber: 'NHD2600042',
  settled: true,
  status: 'Death certificate NHD2600042, confirmed by Dr. Rao: the case can be closed as died.',
  diedAt: DIED_AT,
  otherStay: false,
};

/** Types an instant into a `datetime-local` field, as the doctor would in their own time zone. */
function enter(label: RegExp, iso: string) {
  fireEvent.change(screen.getByLabelText(label), { target: { value: isoToLocal(new Date(iso)) } });
}

function show(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <FluentProvider theme={hc360LightTheme}>
      <QueryClientProvider client={client}>
        <main>
          <h1>Emergency case</h1>
          {node}
        </main>
      </QueryClientProvider>
    </FluentProvider>,
  );
}

// The error bar reflows with its width; jsdom has no ResizeObserver.
beforeAll(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

afterAll(() => {
  vi.unstubAllGlobals();
});

beforeEach(() => {
  vi.clearAllMocks();
});

describe('DispositionSection', () => {
  it('asks a second doctor to close a medico-legal death pending the post-mortem, with the police told, with no accessibility problems', async () => {
    post.mockResolvedValue(ASKED);
    show(<DispositionSection c={{ ...CASE, isMlc: true, mlc: MLC }} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    expect(screen.getByText('No death certificate yet')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: /the certificate waits for the post-mortem/ }));
    expect(screen.getByText(/tell the police first/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Police station/ })).toHaveValue('Adyar');
    enter(/^Time of death/, DIED_AT);
    enter(/^Police told at/, TOLD_AT);
    await userEvent.type(
      screen.getByRole('textbox', { name: /^Who informed them/ }),
      'Dr. Iyer, by phone, to HC 1234 Ravi',
    );
    await userEvent.type(screen.getByRole('textbox', { name: /^Reference/ }), 'GD 52/2026');
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Road accident; no signs of life on arrival');
    await expectNoAxeViolations();
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Asked for approval', expect.stringContaining('second doctor')),
    );
    expect(post).toHaveBeenCalledWith(
      DISPOSITION,
      expect.objectContaining({
        disposition: 'Died',
        certificatePendingPostMortem: true,
        overrideReason: null,
        version: 7,
        diedAt: DIED_AT.replace('Z', '.000Z'),
        policeIntimation: expect.objectContaining({
          policeStation: 'Adyar',
          informedBy: 'Dr. Iyer, by phone, to HC 1234 Ravi',
          reference: 'GD 52/2026',
          intimatedAt: TOLD_AT.replace('Z', '.000Z'),
        }),
      }),
    );
  });

  it('leaves the time of death and the police time for the doctor to enter, and sends nothing without them', async () => {
    post.mockResolvedValue(ASKED);
    show(<DispositionSection c={{ ...CASE, isMlc: true, mlc: MLC }} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    await userEvent.click(screen.getByRole('radio', { name: /the certificate waits for the post-mortem/ }));
    expect(screen.getByLabelText(/^Time of death/)).toHaveValue('');
    expect(screen.getByLabelText(/^Police told at/)).toHaveValue('');
    await userEvent.type(screen.getByRole('textbox', { name: /^Who informed them/ }), 'Dr. Iyer, by phone');
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Road accident; no signs of life on arrival');

    // Nobody declares a time by leaving the form as it opened.
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    expect(await screen.findByText('Enter the time of death as declared.')).toBeInTheDocument();
    enter(/^Time of death/, DIED_AT);
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    expect(await screen.findByText(/record the police station, when the police were told/)).toBeInTheDocument();

    // A time before the patient arrived is another case's, or a mistyped date.
    enter(/^Police told at/, '2026-11-20T04:25:00Z');
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    expect(await screen.findByText(/The police are told of this patient after they arrived/)).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();

    enter(/^Police told at/, TOLD_AT);
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
  });

  it('sends a death through the emergency override only with a clinical reason of ten characters', async () => {
    post.mockResolvedValue({ ...ASKED, kind: 'clinical.er_death_without_certificate' });
    show(<DispositionSection c={CASE} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    expect(screen.queryByRole('radio', { name: /post-mortem/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: /emergency override/ }));
    enter(/^Time of death/, DIED_AT);
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Collapsed in the waiting area; CPR 40 min');
    await userEvent.type(screen.getByRole('textbox', { name: /^Clinical reason/ }), 'Unknown');
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    expect(await screen.findByText(/at least 10 characters/)).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();

    await userEvent.type(
      screen.getByRole('textbox', { name: /^Clinical reason/ }),
      ' cause; MCCD by the physician tomorrow',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));
    await waitFor(() =>
      expect(post).toHaveBeenCalledWith(
        DISPOSITION,
        expect.objectContaining({
          disposition: 'Died',
          certificatePendingPostMortem: false,
          overrideReason: 'Unknown cause; MCCD by the physician tomorrow',
          policeIntimation: null,
        }),
      ),
    );
  });

  it('closes a death at once with the confirmed certificate', async () => {
    post.mockResolvedValue({ ...CASE, disposition: 'Died' });
    show(<DispositionSection c={{ ...CASE, deathCertificate: CERTIFICATE }} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    expect(screen.getByText('Death certificate NHD2600042 confirmed')).toBeInTheDocument();
    expect(
      screen.getByText(/The certificate says .*; the time declared agrees with it within 10 minutes/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('radio')).not.toBeInTheDocument();
    enter(/^Time of death/, '2026-11-21T04:15:00Z');
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Asystole after 30 minutes of CPR');
    await userEvent.click(screen.getByRole('button', { name: 'Record disposition' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Disposition recorded', expect.any(String)));
    expect(post).toHaveBeenCalledWith(
      DISPOSITION,
      expect.objectContaining({
        disposition: 'Died',
        diedAt: '2026-11-21T04:15:00.000Z',
        certificatePendingPostMortem: false,
        overrideReason: null,
      }),
    );
  });

  it('refuses a time of death that does not agree with the certificate, naming the certificate and its time', async () => {
    show(<DispositionSection c={{ ...CASE, deathCertificate: CERTIFICATE }} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    enter(/^Time of death/, '2026-11-21T04:40:00Z');
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Asystole after 30 minutes of CPR');
    await userEvent.click(screen.getByRole('button', { name: 'Record disposition' }));

    expect(
      await screen.findByText(/does not agree with the one on death certificate NHD2600042 .*10 minutes at most/),
    ).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
  });

  it('offers no way to close the case with a certificate that names a stay on the ward, not even the override', async () => {
    show(
      <DispositionSection
        c={{
          ...CASE,
          deathCertificate: {
            ...CERTIFICATE,
            settled: false,
            otherStay: true,
            status:
              'Death certificate NHD2600042 names a stay on the ward, not this emergency visit. Correct the certificate, or close the stay it names.',
          },
        }}
        canDecide
      />,
    );

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    expect(screen.getByText('Death certificate NHD2600042 names a stay on the ward')).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: /emergency override/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('radio')).not.toBeInTheDocument();
    expect(screen.getByText(/Nothing is recorded now: correct the death certificate/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Record disposition' })).toBeDisabled();
  });

  it('offers a certificate not yet confirmed the wait or the override, not the post-mortem path', async () => {
    show(
      <DispositionSection
        c={{
          ...CASE,
          isMlc: true,
          mlc: MLC,
          deathCertificate: {
            ...CERTIFICATE,
            settled: false,
            status: 'Death certificate NHD2600042 is not yet confirmed by a second doctor.',
          },
        }}
        canDecide
      />,
    );

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Died');
    expect(screen.getByText('Death certificate NHD2600042 not yet confirmed')).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: /post-mortem/ })).not.toBeInTheDocument();

    // Waiting for the confirmation records nothing now; the override asks a second doctor instead.
    expect(screen.getByText(/Nothing is recorded now/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Record disposition' })).toBeDisabled();
    await userEvent.click(screen.getByRole('radio', { name: /emergency override/ }));
    expect(screen.queryByText(/Nothing is recorded now/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ask for approval' })).toBeEnabled();
    expect(post).not.toHaveBeenCalled();
  });

  it('asks for an abscondence, using the police intimation the MLC register records', async () => {
    post.mockResolvedValue({ ...ASKED, kind: 'clinical.er_absconded' });
    const intimated = { ...MLC, intimatedAt: '2026-11-21T04:20:00Z', receivedBy: 'HC 1234 Ravi' } as Mlc;
    show(<DispositionSection c={{ ...CASE, isMlc: true, mlc: intimated }} canDecide />);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Disposition' }), 'Absconded');
    expect(screen.getByText(/the police intimation in the MLC register is used/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Police station/ })).not.toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: /^Notes/ }), 'Not in bay A2 at 10:40; security searched');
    await userEvent.click(screen.getByRole('button', { name: 'Ask for approval' }));

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Asked for approval', expect.stringContaining('Another doctor')),
    );
    expect(post).toHaveBeenCalledWith(
      DISPOSITION,
      expect.objectContaining({ disposition: 'Absconded', diedAt: null, policeIntimation: null }),
    );
  });

  it('shows that the case waits for approval, to the doctor and to a reader', () => {
    const waiting: EmergencyCase = {
      ...CASE,
      pendingDisposition: {
        approvalId: 'a1',
        disposition: 'Died',
        summary: 'Emergency case of 21 Nov 2026: close as died, certificate pending post-mortem',
        requestedBy: 'Dr. Meera Iyer',
        requestedAt: '2026-11-21T04:30:00Z',
      },
    };
    show(<DispositionSection c={waiting} canDecide={false} />);

    expect(screen.getByText('Waiting for approval')).toBeInTheDocument();
    expect(screen.getByText(/close as died, certificate pending post-mortem/)).toBeInTheDocument();
    expect(screen.getByText(/A second doctor who confirms death certificates decides it/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open the request' })).toBeInTheDocument();
  });

  it('shows how a death closed: the time, the certificate pending, the police told and who approved', () => {
    show(
      <DispositionSection
        c={{
          ...CASE,
          disposition: 'Died',
          disposedAt: '2026-11-21T04:35:00Z',
          disposedByName: 'Dr. Meera Iyer',
          dispositionNotes: 'Road accident',
          departure: {
            diedAt: '2026-11-21T04:10:00Z',
            deathCertificateNumber: null,
            deathCertificatePending: true,
            certificatePendingPostMortem: true,
            certificateOverrideReason: null,
            policeIntimation: {
              policeStation: 'Adyar',
              intimatedAt: '2026-11-21T04:25:00Z',
              informedBy: 'Dr. Iyer, by phone',
              reference: 'GD 52/2026',
            },
            approvedBy: 'Dr. Anil Rao',
          },
        }}
        canDecide
      />,
    );

    expect(
      screen.getByText(/death certificate pending: the cause of death waits for the post-mortem/),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/Police told: Adyar, .*informed by Dr. Iyer, by phone, ref. GD 52\/2026/),
    ).toBeInTheDocument();
    expect(screen.getByText('Approved by Dr. Anil Rao.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Record disposition|Ask for approval/ })).not.toBeInTheDocument();
  });

  it('tells an approval request from a closed case', () => {
    expect(isApprovalRequest(ASKED)).toBe(true);
    expect(isApprovalRequest(CASE)).toBe(false);
  });
});
