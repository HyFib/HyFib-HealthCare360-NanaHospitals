import { todayIso } from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { addDays } from '@/modules/inpatient/time';
import { fakeServer } from '@/test/appScreen';
import { renderPicker } from '@/test/searchPickers';
import type { DietOrderDto, DietTypeDto } from './api';
import { DietOrderDialog } from './DietOrderDialog';

vi.mock('@/lib/permissions', () => ({ usePermission: () => true }));

// Nil by mouth is scheduled from tomorrow (surgery). The dialog says, before the order is written, what a new diet does
// to it: from today it ends tonight and nil by mouth still starts; from tomorrow it is refused, as the server refuses it.

const DIABETIC: DietTypeDto = {
  id: 'd2',
  code: 'DIABETIC',
  name: 'Diabetic diet',
  description: null,
  category: 'Therapeutic',
  chargeServiceItemId: null,
  chargeServiceCode: null,
  defaultMealSlots: 'Lunch',
  defaultMeals: ['Lunch'],
  displayOrder: 1,
  isActive: true,
  version: 1,
};
const ADMISSION = { admissionId: 'a1', patientId: 'p1', patientName: 'Asha Raman' };

function scheduled(startDate: string): DietOrderDto {
  return {
    id: 'npo',
    admissionId: 'a1',
    admissionNumber: 'IP-1',
    patientId: 'p1',
    uhid: 'U1',
    patientName: 'Asha Raman',
    wardName: 'General ward',
    bedLabel: '7',
    dietTypeId: 'd9',
    dietCode: 'NPO',
    dietName: 'Nil by mouth (NPO)',
    preference: 'Vegetarian',
    restrictions: [],
    allergyNotes: null,
    instructions: null,
    fluidRestrictionMl: null,
    calorieTargetKcal: null,
    mealSlots: 'None',
    meals: [],
    startDate,
    endDate: null,
    status: 'Active',
    source: 'Doctor',
    orderedByName: 'Dr. Rao',
    needsReview: false,
    createdAt: '2026-12-02T04:00:00Z',
    stoppedAt: null,
    stopReason: null,
  };
}

describe('DietOrderDialog with a change scheduled', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('says a diet from today ends before the scheduled change, and refuses one from its day', async () => {
    const tomorrow = addDays(todayIso(), 1);
    const server = fakeServer({
      'GET /api/v1/dietary/diet-types': [DIABETIC],
      'GET /api/v1/dietary/admissions/a1/orders': [scheduled(tomorrow)],
    });
    const user = userEvent.setup();
    renderPicker(<DietOrderDialog admission={ADMISSION} onClose={vi.fn()} />);
    await screen.findByRole('option', { name: 'Diabetic diet (DIABETIC)' });
    await user.selectOptions(screen.getByRole('combobox', { name: /^Diet/ }), 'Diabetic diet (DIABETIC)');

    expect(
      await screen.findByText(/is scheduled from .*this order runs until .*and that change still starts then/),
    ).toBeVisible();
    expect(screen.getByRole('button', { name: 'Order diet' })).toBeEnabled();

    await user.selectOptions(screen.getByRole('combobox', { name: 'Starts' }), 'Tomorrow');

    expect(await screen.findByText(/A change is already scheduled from/)).toBeVisible();
    expect(screen.getByText(/To replace it, withdraw that change first/)).toBeVisible();
    expect(screen.getByRole('button', { name: 'Order diet' })).toBeDisabled();
    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(false));
  });
});
