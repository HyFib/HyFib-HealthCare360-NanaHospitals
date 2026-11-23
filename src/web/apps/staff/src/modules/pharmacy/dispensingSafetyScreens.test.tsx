import type * as Core from '@hc360/core';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ENTRY, ENTRY_ID, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { ANSWERS as COUNTER_ANSWERS } from '@/test/roleAccess/pharmacy';
import type {
  CounterSaleRequest,
  DispenseRequest,
  PharmacySaleCreated,
  QueueEntryDetail,
  RefillRequestDto,
} from './api';
import type { DispensingAlert, DispensingSafetyCheck } from './dispensingSafety';

// A refill (when it is approved into the queue, and again when it is dispensed), an e-prescription dispensed more than a
// day after it was signed and a counter sale get the allergy and interaction check of an e-prescription. What it finds is
// shown before the hand-over and after it; warnings need no reason, and what stops it goes ahead only with the
// pharmacist's clinical reason, sent to the server, which audits it. A product refused for its dosage form or release asks
// for the clinical reason on its line, and, being a substitution, for the substitution's reason and the prescriber's consent.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  localStorage.clear();
});

const ALLERGY: DispensingAlert = {
  key: 'class-allergy:penicillins:x',
  kind: 'ClassAllergy',
  severity: 'Major',
  isBlocking: true,
  message:
    'ALLERGY: Pantoprazole 40 mg tablet belongs to Proton pump inhibitors; the patient is allergic to them (urticaria).',
  detail: null,
};

const DUPLICATE: DispensingAlert = {
  key: 'duplicate:pantoprazole:x:y',
  kind: 'DuplicateTherapy',
  severity: 'Moderate',
  isBlocking: false,
  message:
    'Duplicate therapy: pantoprazole is in both Pantoprazole 40 mg tablet and Pan 40 (already dispensed on NHPS260000498).',
  detail: null,
};

const CROSS: DispensingAlert = {
  key: 'cross-sensitivity:penicillins:z',
  kind: 'CrossSensitivity',
  severity: 'Moderate',
  isBlocking: false,
  message:
    'Possible cross-sensitivity: Paracetamol 500 mg tablet for a patient allergic to Penicillins (rash; moderate).',
  detail: 'About 1-2% of penicillin-allergic patients react to cephalosporins.',
};

/** What the check finds before a hand-over, as the server answers it. */
const found = (...alerts: DispensingAlert[]): DispensingSafetyCheck => ({
  checked: true,
  isBlocked: alerts.some((a) => a.isBlocking),
  alerts,
});

/** The server's refusal of a hand-over: 422 with the code and what it found. */
function refusal(code: string, data: unknown): Response {
  return new Response(JSON.stringify({ title: 'Not allowed', status: 422, code, detail: 'Refused', data }), {
    status: 422,
    headers: { 'content-type': 'application/problem+json' },
  });
}

/** The server's 400 for a field the request left out. */
function invalid(field: string, message: string): Response {
  return new Response(
    JSON.stringify({ title: 'Check the form', status: 400, code: 'validation', errors: { [field]: [message] } }),
    { status: 400, headers: { 'content-type': 'application/problem+json' } },
  );
}

const REASON = 'Allergist confirmed it was a different drug; tolerated last month';

const REFILL: RefillRequestDto = {
  id: '0192a000-0000-7000-8000-00000000f101',
  number: 'NHRF260000007',
  queueEntryId: ENTRY_ID,
  prescriptionNumber: ENTRY.prescriptionNumber,
  patientId: ENTRY.patient.id,
  patientName: ENTRY.patient.fullName,
  uhid: ENTRY.patient.uhid,
  channel: 'Portal',
  status: 'Requested',
  requestedAt: new Date().toISOString(),
  preferredPickupDate: null,
  notes: null,
  rejectReason: null,
  refillEntryId: null,
};

describe('a refill the allergy and interaction check stops', SCREEN_TESTS, () => {
  it('is approved into the queue only with the clinical reason, which is sent', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      'GET /api/v1/pharmacy/refills': paged([REFILL]),
      [`POST /api/v1/pharmacy/refills/${REFILL.id}/approve`]: (request: FakeRequest) =>
        (request.body as { safetyOverrideReason?: string } | null)?.safetyOverrideReason
          ? { queueEntryId: ENTRY_ID }
          : refusal('pharmacy.safety_block', [ALLERGY]),
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/refills');

    await user.click(await screen.findByRole('button', { name: 'Approve' }, SLOW));
    const dialog = await screen.findByRole(
      'alertdialog',
      { name: `Approve the refill for ${REFILL.patientName}?` },
      SLOW,
    );
    const approve = within(dialog).getByRole('button', { name: 'Approve and queue' });
    await waitFor(() => expect(approve).toBeEnabled(), SLOW);
    await user.click(approve);

    // What the check found, and the reason it asks for before the refill goes ahead.
    expect(await within(dialog).findByText(ALLERGY.message, {}, SLOW)).toBeInTheDocument();
    const anyway = within(dialog).getByRole('button', { name: 'Approve anyway' });
    expect(anyway).toBeDisabled();
    const reason = within(dialog).getByRole('textbox', { name: /Clinical reason for queuing the refill anyway/ });
    await user.type(reason, 'Checked');
    expect(await within(dialog).findByText(/at least 10 characters\)\./)).toBeInTheDocument();
    expect(anyway).toBeDisabled();
    await user.type(reason, ` ${REASON}`);
    await user.click(anyway);

    await waitFor(
      () => expect(server.requests.filter((r) => r.path.endsWith('/approve')).map((r) => r.body)).toHaveLength(2),
      SLOW,
    );
    const [first, second] = server.requests.filter((r) => r.path.endsWith('/approve'));
    expect(first?.body).toBeNull();
    expect(second?.body).toEqual({ safetyOverrideReason: `Checked ${REASON}` });
  });

  it('is dispensed only with the clinical reason, which is sent with the dispensing', async () => {
    stubBrowserApis();
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f171',
      invoiceNumber: 'NHPS260000513',
      netAmount: 206.1,
      paidAmount: 206.1,
      dueAmount: 0,
      status: 'Paid',
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      [`GET /api/v1/pharmacy/queue/${ENTRY_ID}`]: { ...ENTRY, refillOfEntryId: '0192a000-0000-7000-8000-000000000e09' },
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'GET /api/v1/emr/patients/*': { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
      'GET /api/v1/patients/*': (request: FakeRequest) =>
        request.path.endsWith('/visits') ? paged([]) : request.path.endsWith('/payer') ? { current: null } : undefined,
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/dispense`]: (request: FakeRequest) =>
        (request.body as DispenseRequest).safetyOverrideReason ? sale : refusal('pharmacy.safety_block', [ALLERGY]),
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    await user.click(
      await screen.findByRole(
        'checkbox',
        { name: "I have checked the prescription, the patient's identity and the quantity" },
        SLOW,
      ),
    );
    const dispense = await screen.findByRole('button', { name: /^Dispense and bill/ }, SLOW);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    // Refused with what the check found: the reason is asked for, and the dispensing waits for it.
    expect(await screen.findByText(ALLERGY.message, {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(dispense).toBeDisabled(), SLOW);
    await user.type(screen.getByRole('textbox', { name: /Clinical reason for dispensing the refill anyway/ }), REASON);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    expect(await screen.findByRole('dialog', { name: 'Dispensed' }, SLOW)).toBeInTheDocument();
    const sent = server.requests.filter((r) => r.path.endsWith('/dispense')).map((r) => r.body as DispenseRequest);
    expect(sent).toHaveLength(2);
    expect(sent[0]?.safetyOverrideReason).toBeUndefined();
    expect(sent[1]?.safetyOverrideReason).toBe(REASON);
  });
});

describe('a brand of a generically prescribed medicine refused for its dosage form or release', SCREEN_TESTS, () => {
  it('asks for the clinical reason, the reason for the substitution and the consent on its line, and sends them', async () => {
    stubBrowserApis();
    // The doctor prescribed pantoprazole by its generic name, with no dosage form on the line: the brand chosen is no match.
    const generic = { ...ENTRY.lines[1]!, drugItemId: null, drugName: 'Pantoprazole', dosageForm: null };
    const entry: QueueEntryDetail = { ...ENTRY, lines: [generic] };
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f172',
      invoiceNumber: 'NHPS260000514',
      netAmount: 117.6,
      paidAmount: 117.6,
      dueAmount: 0,
      status: 'Paid',
      safetyAlerts: [],
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...COUNTER_ANSWERS,
      [`GET /api/v1/pharmacy/queue/${ENTRY_ID}`]: entry,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'GET /api/v1/emr/patients/*': { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
      'GET /api/v1/patients/*': (request: FakeRequest) =>
        request.path.endsWith('/visits') ? paged([]) : request.path.endsWith('/payer') ? { current: null } : undefined,
      // The server's rules (SubstitutionPolicy): the prescribed item is never refused; a brand for a generic line, or a
      // substitute, of another form or one that cannot be read is refused without the form reason, and, given with it, is a
      // substitution, with its reason and the prescriber's consent.
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/dispense`]: (request: FakeRequest) => {
        for (const line of (request.body as DispenseRequest).lines) {
          const prescribed = entry.lines.find((l) => l.id === line.queueLineId);
          if (!prescribed || prescribed.drugItemId === line.itemId) {
            continue;
          }
          if (!line.formOverrideReason) {
            return refusal('pharmacy.substitution_form_mismatch', {
              queueLineId: line.queueLineId,
              prescribed: 'unknown form',
              dispensed: 'tablet (no release marker)',
            });
          }
          if (!line.substitutionReason) {
            return invalid('substitutionReason', 'Give the reason for the substitution.');
          }
          if (!line.prescriberConsent) {
            return refusal('pharmacy.substitution_consent', null);
          }
        }
        return sale;
      },
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    // The pharmacist chooses the brand in stock: the same generic, so no consent is asked for yet.
    await user.click(
      await screen.findByRole('button', { name: 'Give a generic equivalent (brand substitution)' }, SLOW),
    );
    const choose = await screen.findByRole('dialog', { name: 'Give another product for Pantoprazole' }, SLOW);
    await user.click(await within(choose).findByRole('option', { name: /Pantoprazole 40 mg tablet/ }, SLOW));
    expect(within(choose).getByText('Same generic as prescribed: no consent needed.')).toBeInTheDocument();
    await user.click(within(choose).getByRole('button', { name: 'Use this product' }));

    const dispense = await screen.findByRole('button', { name: /^Dispense and bill/ }, SLOW);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    // Refused for its form: the line asks for the clinical reason, the reason for the substitution and the consent.
    const giving = 'Pantoprazole 40 mg tablet for Pantoprazole';
    const formReason = await screen.findByRole('textbox', { name: `Clinical reason for giving ${giving}` }, SLOW);

    // Choosing the brand again: the dialog agrees with the line's panel (a substitution), not "no consent needed".
    await user.click(
      await screen.findByRole('button', { name: 'Give a generic equivalent (brand substitution)' }, SLOW),
    );
    const again = await screen.findByRole('dialog', { name: 'Give another product for Pantoprazole' }, SLOW);
    await user.click(await within(again).findByRole('option', { name: /Pantoprazole 40 mg tablet/ }, SLOW));
    expect(within(again).queryByText('Same generic as prescribed: no consent needed.')).not.toBeInTheDocument();
    expect(within(again).getByRole('textbox', { name: /Reason for the substitution/ })).toBeInTheDocument();
    await user.click(within(again).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByText(/Prescribed unknown form; giving tablet \(no release marker\)/)).toBeInTheDocument();
    expect(screen.getByText(/Giving Pantoprazole 40 mg tablet \(substitution\)/)).toBeInTheDocument();
    await waitFor(() => expect(dispense).toBeDisabled(), SLOW);
    await user.type(formReason, REASON);
    expect(dispense).toBeDisabled();
    await user.type(
      screen.getByRole('textbox', { name: `Reason for the substitution of ${giving}` }),
      'Only this brand in stock',
    );
    expect(dispense).toBeDisabled();
    await user.click(screen.getByRole('checkbox', { name: `The prescriber agreed to giving ${giving}` }));
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    expect(await screen.findByRole('dialog', { name: 'Dispensed' }, SLOW)).toBeInTheDocument();
    const sent = server.requests.filter((r) => r.path.endsWith('/dispense')).map((r) => r.body as DispenseRequest);
    // Refused once for the form, then dispensed: never sent without the substitution's reason or the consent.
    expect(sent).toHaveLength(2);
    expect(sent[1]!.lines.length).toBeGreaterThan(0);
    expect(
      sent[1]!.lines.every(
        (l) =>
          l.formOverrideReason === REASON && l.substitutionReason === 'Only this brand in stock' && l.prescriberConsent,
      ),
    ).toBe(true);
  });
});

describe('a counter sale the allergy and interaction check stops', SCREEN_TESTS, () => {
  it('is completed only with the clinical reason, which is sent with the sale', async () => {
    stubBrowserApis();
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f173',
      invoiceNumber: 'NHPS260000515',
      netAmount: 2,
      paidAmount: 2,
      dueAmount: 0,
      status: 'Paid',
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...COUNTER_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'POST /api/v1/pharmacy/sales/counter': (request: FakeRequest) =>
        (request.body as CounterSaleRequest).safetyOverrideReason ? sale : refusal('pharmacy.safety_block', [ALLERGY]),
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen('/pharmacy/sale');

    await user.type(await screen.findByRole('combobox', { name: /^Find medicine/ }, SLOW), 'Paracetamol');
    await user.click(await screen.findByRole('option', { name: /Paracetamol 500 mg tablet/ }, SLOW));
    const complete = await screen.findByRole('button', { name: /^Complete sale/ }, SLOW);
    await waitFor(() => expect(complete).toBeEnabled(), SLOW);
    await user.click(complete);

    // Refused with what the check found: the sale waits for the reason.
    expect(await screen.findByText(ALLERGY.message, {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(complete).toBeDisabled(), SLOW);
    await user.type(screen.getByRole('textbox', { name: /Clinical reason for selling it anyway/ }), REASON);
    await waitFor(() => expect(complete).toBeEnabled(), SLOW);
    await user.click(complete);

    await waitFor(
      () => expect(server.requests.filter((r) => r.path === '/api/v1/pharmacy/sales/counter')).toHaveLength(2),
      SLOW,
    );
    const sent = server.requests
      .filter((r) => r.path === '/api/v1/pharmacy/sales/counter')
      .map((r) => r.body as CounterSaleRequest);
    expect(sent[0]?.safetyOverrideReason).toBeUndefined();
    expect(sent[1]?.safetyOverrideReason).toBe(REASON);
  });
});

describe('what the allergy and interaction check finds before the hand-over', SCREEN_TESTS, () => {
  it('shows a refill its warnings before it is approved, and approves it without a reason', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      'GET /api/v1/pharmacy/refills': paged([REFILL]),
      [`POST /api/v1/pharmacy/refills/${REFILL.id}/safety-check`]: found(DUPLICATE),
      [`POST /api/v1/pharmacy/refills/${REFILL.id}/approve`]: { queueEntryId: ENTRY_ID, safetyAlerts: [DUPLICATE] },
    });
    const user = userEvent.setup();
    openScreen('/pharmacy/refills');

    await user.click(await screen.findByRole('button', { name: 'Approve' }, SLOW));
    const dialog = await screen.findByRole(
      'alertdialog',
      { name: `Approve the refill for ${REFILL.patientName}?` },
      SLOW,
    );

    // The warning is shown before the approval; it asks for no reason.
    expect(await within(dialog).findByText(DUPLICATE.message, {}, SLOW)).toBeInTheDocument();
    expect(within(dialog).queryByRole('textbox', { name: /Clinical reason/ })).not.toBeInTheDocument();
    const approve = within(dialog).getByRole('button', { name: 'Approve and queue' });
    await waitFor(() => expect(approve).toBeEnabled(), SLOW);
    await user.click(approve);

    await waitFor(() => expect(server.requests.filter((r) => r.path.endsWith('/approve'))).toHaveLength(1), SLOW);
    expect(server.requests.find((r) => r.path.endsWith('/approve'))?.body).toBeNull();
  });

  it('asks for the reason before a late dispensing it blocks, sends it with the first attempt and shows the findings after', async () => {
    stubBrowserApis();
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f174',
      invoiceNumber: 'NHPS260000516',
      netAmount: 206.1,
      paidAmount: 206.1,
      dueAmount: 0,
      status: 'Paid',
      safetyAlerts: [ALLERGY, DUPLICATE],
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'GET /api/v1/emr/patients/*': { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
      'GET /api/v1/patients/*': (request: FakeRequest) =>
        request.path.endsWith('/visits') ? paged([]) : request.path.endsWith('/payer') ? { current: null } : undefined,
      // Signed three days ago: the dispensing is checked again, and an allergy recorded since stops it.
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/safety-check`]: found(ALLERGY, DUPLICATE),
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/dispense`]: (request: FakeRequest) =>
        (request.body as DispenseRequest).safetyOverrideReason
          ? sale
          : refusal('pharmacy.safety_block', [ALLERGY, DUPLICATE]),
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    await user.click(
      await screen.findByRole(
        'checkbox',
        { name: "I have checked the prescription, the patient's identity and the quantity" },
        SLOW,
      ),
    );
    // Before anything is sent: what stops it, the warning, and the reason it asks for.
    expect(await screen.findByText(ALLERGY.message, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(DUPLICATE.message)).toBeInTheDocument();
    const dispense = await screen.findByRole('button', { name: /^Dispense and bill/ }, SLOW);
    expect(dispense).toBeDisabled();
    await user.type(screen.getByRole('textbox', { name: /Clinical reason for dispensing it anyway/ }), REASON);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    // Dispensed at the first attempt, with the reason; what the check found is shown after, for counselling.
    const done = await screen.findByRole('dialog', { name: 'Dispensed' }, SLOW);
    expect(within(done).getByText(ALLERGY.message)).toBeInTheDocument();
    expect(within(done).getByText(DUPLICATE.message)).toBeInTheDocument();
    const sent = server.requests.filter((r) => r.path.endsWith('/dispense')).map((r) => r.body as DispenseRequest);
    expect(sent.map((r) => r.safetyOverrideReason)).toEqual([REASON]);
    expect(server.requests.find((r) => r.path.endsWith('/safety-check'))?.body).toEqual({
      lines: ENTRY.lines.map((l) => ({ queueLineId: l.id, itemId: l.drugItemId })),
    });
  });

  it('measures the day since signing to the time on the paper for a paper sale, and asks for no reason within it', async () => {
    stubBrowserApis();
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f175',
      invoiceNumber: 'NHPS260000517',
      netAmount: 206.1,
      paidAmount: 206.1,
      dueAmount: 0,
      status: 'Paid',
      safetyAlerts: [],
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'GET /api/v1/emr/patients/*': { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
      'GET /api/v1/patients/*': (request: FakeRequest) =>
        request.path.endsWith('/visits') ? paged([]) : request.path.endsWith('/payer') ? { current: null } : undefined,
      // Signed three days ago: checked as of now it blocks; as of the paper's time, within a day of signing, it is not checked.
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/safety-check`]: (request: FakeRequest) =>
        (request.body as { paperAt?: string } | null)?.paperAt
          ? { checked: false, isBlocked: false, alerts: [] }
          : found(ALLERGY),
      // Handed over as now it is refused (the reason is sent but the findings changed meanwhile); on paper within the day, it goes through.
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/dispense`]: (request: FakeRequest) =>
        (request.body as DispenseRequest).paper ? sale : refusal('pharmacy.safety_block', [ALLERGY]),
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    await user.click(
      await screen.findByRole(
        'checkbox',
        { name: "I have checked the prescription, the patient's identity and the quantity" },
        SLOW,
      ),
    );

    // Attempted as now first: refused with the allergy, which the screen stores with the reason it asks for.
    await user.type(
      await screen.findByRole('textbox', { name: /Clinical reason for dispensing it anyway/ }, SLOW),
      REASON,
    );
    const attempt = await screen.findByRole('button', { name: /^Dispense and bill/ }, SLOW);
    await waitFor(() => expect(attempt).toBeEnabled(), SLOW);
    await user.click(attempt);
    await waitFor(() => expect(server.requests.filter((r) => r.path.endsWith('/dispense'))).toHaveLength(1), SLOW);

    // Then written on paper within the day: the stored refusal is not reused for the other time.
    await user.click(await screen.findByRole('checkbox', { name: 'Sale written on paper during a downtime' }, SLOW));
    await user.type(screen.getByRole('textbox', { name: /Sale number on the paper/ }), 'PS-1042');
    const written = new Date(Date.now() - 60 * 60_000);
    const pad = (n: number) => String(n).padStart(2, '0');
    fireEvent.change(screen.getByLabelText(/Sold on the paper at/), {
      target: {
        value: `${written.getFullYear()}-${pad(written.getMonth() + 1)}-${pad(written.getDate())}T${pad(written.getHours())}:${pad(written.getMinutes())}`,
      },
    });

    // The check is asked for the time on the paper, which is not checked: no reason is asked for, and the sale goes ahead.
    await waitFor(
      () =>
        expect(
          server.requests.some(
            (r) => r.path.endsWith('/safety-check') && Boolean((r.body as { paperAt?: string } | null)?.paperAt),
          ),
        ).toBe(true),
      SLOW,
    );
    const dispense = await screen.findByRole('button', { name: /^Dispense and bill/ }, SLOW);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    expect(screen.queryByRole('textbox', { name: /Clinical reason for dispensing it anyway/ })).not.toBeInTheDocument();
    await user.click(dispense);
    expect(await screen.findByRole('dialog', { name: 'Dispensed' }, SLOW)).toBeInTheDocument();
    const sent = server.requests.filter((r) => r.path.endsWith('/dispense')).map((r) => r.body as DispenseRequest);
    expect(sent.map((r) => r.safetyOverrideReason)).toEqual([REASON, undefined]);
    // The check was asked for the very time the paper carries.
    const paperAt = sent[1]?.paper?.at;
    expect(paperAt).toBeTruthy();
    const checks = server.requests
      .filter((r) => r.path.endsWith('/safety-check'))
      .map((r) => r.body as { paperAt?: string });
    expect(checks.at(-1)?.paperAt).toBe(paperAt);
  });

  it('shows a counter sale its warnings before and after it, and sells without a reason', async () => {
    stubBrowserApis();
    const sale: PharmacySaleCreated = {
      id: '0192a000-0000-7000-8000-00000000f175',
      invoiceNumber: 'NHPS260000517',
      netAmount: 2,
      paidAmount: 2,
      dueAmount: 0,
      status: 'Paid',
      safetyAlerts: [CROSS],
    };
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...COUNTER_ANSWERS,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
      'POST /api/v1/pharmacy/sales/safety-check': found(CROSS),
      'POST /api/v1/pharmacy/sales/counter': sale,
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen('/pharmacy/sale');

    await user.type(await screen.findByRole('combobox', { name: /^Find medicine/ }, SLOW), 'Paracetamol');
    await user.click(await screen.findByRole('option', { name: /Paracetamol 500 mg tablet/ }, SLOW));

    // Shown before the sale, with no reason asked.
    expect(await screen.findByText(CROSS.message, {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Clinical reason/ })).not.toBeInTheDocument();
    const complete = await screen.findByRole('button', { name: /^Complete sale/ }, SLOW);
    await waitFor(() => expect(complete).toBeEnabled(), SLOW);
    await user.click(complete);

    // And after it.
    const done = await screen.findByRole('dialog', { name: 'Sale complete' }, SLOW);
    expect(within(done).getByText(CROSS.message)).toBeInTheDocument();
    const sent = server.requests.find((r) => r.path === '/api/v1/pharmacy/sales/counter')?.body as CounterSaleRequest;
    expect(sent.safetyOverrideReason).toBeUndefined();
    const asked = server.requests.find((r) => r.path === '/api/v1/pharmacy/sales/safety-check')?.body as {
      patientId: string | null;
      itemIds: string[];
    };
    expect(asked.patientId).toBeNull();
    expect(asked.itemIds).toHaveLength(1);
  });
});
