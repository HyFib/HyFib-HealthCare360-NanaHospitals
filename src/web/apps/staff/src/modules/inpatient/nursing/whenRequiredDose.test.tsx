import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as NursingApi from '../nursingApi';
import { AdHocDoseDialog } from './PatientMar';

// A medicine ordered only when required says how soon the next dose may go and how many at most in 24 hours (review
// MAR-1). The extra-dose dialog shows the order's limits, and the server's refusal of a dose given sooner says when the
// next may go.

const addAdHocDose = vi.hoisted(() => vi.fn());
vi.mock('../nursingApi', async (importOriginal) => {
  const actual = await importOriginal<typeof NursingApi>();
  return { ...actual, nursingApi: { ...actual.nursingApi, addAdHocDose } };
});
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const paracetamol: NursingApi.MedicationOrderDto = {
  id: 'o1',
  prescriptionId: null,
  drugItemId: 'i1',
  drugName: 'Paracetamol 500 mg Tablet',
  genericName: 'Paracetamol',
  strength: '500 mg',
  dose: '1 tab',
  route: 'Oral',
  frequency: 'SOS',
  durationDays: 3,
  startAt: '2026-12-02T02:30:00Z',
  endAt: null,
  instructions: 'For fever above 100 F',
  isControlledDrug: false,
  isHighAlert: false,
  isAsNeeded: true,
  source: 'Manual',
  status: 'Active',
  lastDispensedAt: null,
  stoppedAt: null,
  stopReason: null,
  roundTimes: [],
  mode: 'Written',
  isEmergency: false,
  orderedByPractitionerId: null,
  orderedByName: null,
  enteredByName: null,
  awaitingCountersignature: false,
  countersignDueAt: null,
  countersignOverdue: false,
  countersignedAt: null,
  countersignedByName: null,
  stopPending: false,
  stopRequestedAt: null,
  stopRequestedByName: null,
  stopRequestReason: null,
  stopCountersignOverdue: false,
  dosesHeld: false,
  canCountersign: false,
  version: 1,
  minIntervalHours: 6,
  maxDosesPer24Hours: 3,
  limits: 'at least 6 hours apart, at most 3 doses in 24 hours',
};

function openExtra(order: NursingApi.MedicationOrderDto) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FluentProvider theme={webLightTheme}>
        <AdHocDoseDialog admissionId="a1" patientId="p1" orders={[order]} onClose={vi.fn()} />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  addAdHocDose.mockReset();
});

describe('a dose of a medicine given when required', () => {
  it("shows the order's limits", () => {
    openExtra(paracetamol);

    expect(
      screen.getByText('Given when required, at least 6 hours apart, at most 3 doses in 24 hours.'),
    ).toBeInTheDocument();
  });

  it('shows no limits for an order that has none', () => {
    openExtra({ ...paracetamol, minIntervalHours: null, maxDosesPer24Hours: null, limits: null });

    expect(screen.queryByText(/Given when required/)).not.toBeInTheDocument();
  });

  it('says when the next dose may go when the server refuses one given sooner', async () => {
    const message =
      'Paracetamol 500 mg Tablet was last given at 02-12-2026 08:00. At least 6 hours go between its doses, so the next may be given from 02-12-2026 14:00.';
    addAdHocDose.mockRejectedValue(
      new ApiError({ status: 422, title: 'Cannot complete this action', code: 'mar.prn_too_soon', detail: message }),
    );
    openExtra(paracetamol);

    await userEvent.click(screen.getByRole('button', { name: 'Record as given' }));

    expect(await screen.findByText(message)).toBeInTheDocument();
  });
});
