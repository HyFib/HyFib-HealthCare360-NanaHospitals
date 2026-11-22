import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type { DuplicateCandidate } from '@/modules/patients/api';
import type * as CrmApi from './api';
import { crmApi, type LeadDetail } from './api';
import { ConvertLeadDialog } from './ConvertLeadDialog';

// A lead registered as a new patient goes through the Patients module's duplicate check (FO-01): over a likely
// duplicate the desk says why the lead is somebody else, and the registration carries the reason and the records shown.
// The server and the toasts are outside the test.
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof CrmApi>();
  return { ...actual, crmApi: { ...actual.crmApi, convertLead: vi.fn() } };
});
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
vi.mock('@/lib/permissions', () => ({ usePermission: () => true }));
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => vi.fn() }));

// The message bars reflow with the dialog's width; jsdom has no ResizeObserver.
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

const lead: LeadDetail = {
  id: '0192a000-0000-7000-8000-000000000c01',
  leadNumber: 'NHLD26000041',
  name: 'Ravi Kumar',
  phone: '+919876543210',
  email: null,
  gender: 'Male',
  ageYears: 45,
  city: 'Theni',
  source: 'HealthCamp',
  sourceDetail: null,
  campaignId: null,
  referringDoctorId: null,
  interestDepartmentId: null,
  interestPackage: null,
  notes: null,
  status: 'Qualified',
  lostReason: null,
  ownerUserId: null,
  nextFollowUpAt: null,
  lastContactedAt: null,
  convertedPatientId: null,
  convertedAppointmentId: null,
  convertedAt: null,
  activities: [],
  version: 4,
};

const brother: DuplicateCandidate = {
  id: '0192a000-0000-7000-8000-000000000301',
  uhid: 'NH26000123',
  fullName: 'Ravi Kumar',
  gender: 'Male',
  age: '44 Y',
  phoneMasked: '98XXXXXX10',
  score: 90,
  reason: 'Same mobile number and first name',
};

beforeEach(() => {
  vi.clearAllMocks();
});

describe('converting a lead the duplicate check holds', () => {
  it('registers the lead as somebody else only with a reason, naming the records shown', async () => {
    const user = userEvent.setup();
    vi.mocked(crmApi.convertLead)
      .mockRejectedValueOnce(
        new ApiError({
          status: 409,
          title: 'Conflict',
          code: 'patient.possible_duplicate',
          detail: 'May be registered.',
          data: [brother],
        }),
      )
      .mockResolvedValueOnce({
        leadId: lead.id,
        patientId: '0192a000-0000-7000-8000-000000000009',
        uhid: 'NH26000301',
        appointmentId: null,
      });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <FluentProvider theme={webLightTheme}>
          <ConvertLeadDialog open onClose={vi.fn()} lead={lead} />
        </FluentProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole('button', { name: 'Register and convert' }));
    const confirm = await screen.findByRole('button', { name: 'It is a different person, register' });
    expect(screen.getByText('NH26000123', { exact: false })).toBeInTheDocument();
    expect(confirm).toBeDisabled();
    await user.type(
      screen.getByRole('textbox', { name: /Why is the lead a different person/ }),
      'His brother, same family phone',
    );
    await user.click(confirm);

    expect(await screen.findByText('Lead converted')).toBeInTheDocument();
    expect(crmApi.convertLead).toHaveBeenLastCalledWith(
      lead.id,
      expect.objectContaining({
        registerPatient: expect.objectContaining({
          confirmedNotDuplicate: true,
          notDuplicateReason: 'His brother, same family phone',
          notDuplicateOf: [brother.id],
        }),
      }),
    );
  });
});
