import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { closeDrafts, draftStorage, draftStorageKey, useDrafts, useSession, type AuthUser } from '@hc360/core';
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useEffect } from 'react';
import { useForm, type UseFormReturn } from 'react-hook-form';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { patientDraftKey, usePatientFormDraft } from './patientFormDraft';

/**
 * Drafts of forms about one patient (admitting, a lab order, a surgery booking) are kept under the patient chosen on the
 * form, and offered again on that patient's form only (review W-4): one draft for every patient let "Restore it" put the
 * patient of an unfinished form on another patient's form.
 */

interface Patient {
  id: string;
  uhid: string;
  fullName: string;
}

interface Order {
  patient: Patient | null;
  notes: string;
}

const user: AuthUser = {
  id: 'u-desk',
  userName: 'desk',
  displayName: 'Front Desk',
  type: 'staff',
  facilityId: null,
  facilityName: null,
  practitionerId: null,
  patientId: null,
  roles: ['FrontOffice'],
  permissions: [],
  facilities: [],
  mfaEnabled: false,
  hasPin: true,
  mustChangePassword: false,
  restriction: null,
};

const ravi: Patient = { id: 'p-ravi', uhid: 'NH26000101', fullName: 'Ravi Kumar' };
const sita: Patient = { id: 'p-sita', uhid: 'NH26000202', fullName: 'Sita Devi' };

const FORM = 'lab-order-new';

/** A draft of the form as useFormDraft keeps it, under the key given. */
function keep(key: string, value: Order) {
  draftStorage.setItem(draftStorageKey(user.id, key), JSON.stringify({ value, savedAt: Date.now() - 5 * 60_000 }));
}

function kept(key: string): Order | null {
  const raw = draftStorage.getItem(draftStorageKey(user.id, key));
  return raw ? (JSON.parse(raw) as { value: Order }).value : null;
}

function OrderForm({
  patient,
  onForm,
}: {
  patient: Patient | null;
  onForm: (form: UseFormReturn<Order>, clear: () => void) => void;
}) {
  const form = useForm<Order>({ defaultValues: { patient, notes: '' } });
  const draft = usePatientFormDraft(form, FORM, (_, ofPatient) =>
    ofPatient ? 'An order for this patient was found.' : 'An order was found.',
  );
  useEffect(() => {
    onForm(form, draft.clear);
  }, [onForm, form, draft.clear]);
  return <FluentProvider theme={webLightTheme}>{draft.offer}</FluentProvider>;
}

/**
 * The order form, opened for `patient` (or none): what it shows, choosing its patient as the picker does, typing its notes
 * (kept by the draft's timer, which a test that types fakes), placing the order and closing it.
 */
function openOrder(patient: Patient | null) {
  let form: UseFormReturn<Order> | null = null;
  let clear: () => void = () => undefined;
  const { unmount } = render(
    <OrderForm
      patient={patient}
      onForm={(opened, clearDraft) => {
        form = opened;
        clear = clearDraft;
      }}
    />,
  );
  return {
    shown: () => form!.getValues(),
    pick: (next: Patient | null) => act(() => form!.setValue('patient', next, { shouldDirty: true })),
    type: (notes: string) => {
      act(() => form!.setValue('notes', notes, { shouldDirty: true }));
      act(() => vi.advanceTimersByTime(5_000));
    },
    place: () => {
      clear();
      unmount();
    },
    close: () => unmount(),
  };
}

beforeEach(() => {
  useSession.setState({ status: 'authenticated', accessToken: 't1', expiresAt: null, user, locked: false });
  // The user's drafts are open, as they are once the server's key has come (in memory only here: no key is given).
  useDrafts.setState({ openFor: user.id });
  // The restore bar measures itself, which jsdom cannot.
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  closeDrafts();
  localStorage.clear();
  useSession.setState({ status: 'unknown', accessToken: null, expiresAt: null, user: null, locked: false });
});

describe('the draft of a form about a patient', () => {
  it("is not offered on another patient's form", () => {
    keep(patientDraftKey(FORM, ravi.id), { patient: ravi, notes: 'Fasting since 8' });

    openOrder(sita);

    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
  });

  it("is offered on its own patient's form, and restoring it keeps that patient", async () => {
    keep(patientDraftKey(FORM, ravi.id), { patient: ravi, notes: 'Fasting since 8' });

    const order = openOrder(ravi);
    expect(screen.getByText('An order for this patient was found.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Restore it' }));

    expect(order.shown()).toEqual({ patient: ravi, notes: 'Fasting since 8' });
  });

  it('is offered once its patient is chosen on a form opened without one', async () => {
    keep(patientDraftKey(FORM, ravi.id), { patient: ravi, notes: 'Fasting since 8' });
    const order = openOrder(null);
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();

    order.pick(sita);
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();

    order.pick(ravi);
    expect(await screen.findByRole('button', { name: 'Restore it' })).toBeInTheDocument();
  });

  it('typed before a patient was chosen is offered only on a form with none chosen', () => {
    keep(patientDraftKey(FORM, null), { patient: null, notes: 'Two tubes' });

    const order = openOrder(null);
    expect(screen.getByText('An order was found.')).toBeInTheDocument();

    order.pick(ravi);
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
  });

  it("is never offered for one patient when it holds another's form, whatever it was kept under", () => {
    keep(patientDraftKey(FORM, ravi.id), { patient: sita, notes: 'Fasting since 8' });
    // As an older HC360 kept it: one key for every patient.
    keep(FORM, { patient: sita, notes: 'Fasting since 8' });

    openOrder(ravi);

    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
  });

  it('is kept under a key that does not name the patient', () => {
    const id = '0192a000-0000-7000-8000-00000000e901';

    expect(patientDraftKey(FORM, id)).not.toContain(id);
    expect(patientDraftKey(FORM, id)).toBe(patientDraftKey(FORM, id));
    expect(patientDraftKey(FORM, id)).not.toBe(patientDraftKey(FORM, '0192a000-0000-7000-8000-00000000e902'));
  });

  it('typed before a patient was chosen goes with that patient: once the order is placed, a new form offers nothing', () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const order = openOrder(null);
    order.type('Two tubes, fasting');
    expect(kept(patientDraftKey(FORM, null))?.notes).toBe('Two tubes, fasting');

    order.pick(ravi);
    order.place();

    openOrder(null);
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
    expect(kept(patientDraftKey(FORM, null))).toBeNull();
    expect(kept(patientDraftKey(FORM, ravi.id))).toBeNull();
  });

  it("typed before a patient was chosen is offered on that patient's form once they are chosen, not on a blank one", () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const order = openOrder(null);
    order.type('Two tubes, fasting');
    order.pick(ravi);
    order.close();

    // The next order, another patient's perhaps: nothing of Ravi's is offered on it.
    const next = openOrder(null);
    expect(screen.queryByRole('button', { name: 'Restore it' })).not.toBeInTheDocument();
    next.close();

    openOrder(ravi);
    expect(screen.getByRole('button', { name: 'Restore it' })).toBeInTheDocument();
    expect(kept(patientDraftKey(FORM, ravi.id))).toEqual({ patient: ravi, notes: 'Two tubes, fasting' });
  });

  it('of a patient stays kept, on offer, when that patient is chosen on a form opened without one', () => {
    keep(patientDraftKey(FORM, ravi.id), { patient: ravi, notes: 'Fasting since 8' });
    const order = openOrder(null);

    // The form now holds Ravi and nothing else: that is not kept over his order on offer.
    order.pick(ravi);

    expect(screen.getByRole('button', { name: 'Restore it' })).toBeInTheDocument();
    expect(kept(patientDraftKey(FORM, ravi.id))?.notes).toBe('Fasting since 8');
  });

  it('is kept under the patient chosen on the form while it is typed in', () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const order = openOrder(null);

    order.pick(ravi);
    act(() => vi.advanceTimersByTime(5_000));

    expect(kept(patientDraftKey(FORM, ravi.id))?.patient).toEqual(ravi);
    expect(kept(patientDraftKey(FORM, null))).toBeNull();
    expect(kept(FORM)).toBeNull();
  });
});
