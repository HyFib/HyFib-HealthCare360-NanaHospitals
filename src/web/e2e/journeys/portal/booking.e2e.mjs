import { capturePdf, evidence, expect, istDate, test } from '../../lib/fixtures.mjs';
import {
  bookAndPayOnPortal,
  bookableDoctor,
  confirmWithUhid,
  futureSlots,
  ensureTrainingGateway,
  openDoctorFromList,
  pickSlot,
  registerPatientApi,
  stripSlots,
  timeLabel,
} from './helpers.mjs';

// PP-03 (and OA-01..05): the patient finds a doctor, books a slot and pays online; the booking is paid in the database,
// the gateway, the outbox and the front office's list.

test('PP-03: a patient books a slot with a doctor and pays online, and the hospital sees it paid', async ({
  api,
  patient,
  staff,
  db,
  clock,
}) => {
  const started = await clock.now();
  const frontoffice = await api('frontoffice');
  const person = await registerPatientApi(frontoffice);
  await ensureTrainingGateway(api);
  const doctor = await bookableDoctor(db);
  const slot = (await stripSlots(api, doctor.id))[3];
  const fee = Number(
    db.value(`select consultation_fee_new from org.practitioners where id = :'id'`, { id: doctor.id }),
  );
  expect(fee, 'the doctor has a published first-visit fee').toBeGreaterThan(0);
  let page;

  await test.step('the patient signs in with the code and confirms the record is theirs', async () => {
    page = await patient(person.phone);
    await confirmWithUhid(page, person.uhid);
    await expect(page.getByText(person.first).first()).toBeVisible();
  });

  await test.step('finds the doctor by speciality, picks the day and time, and pays online', async () => {
    await openDoctorFromList(page, doctor);
    await expect(page.getByText(`₹${fee}`).first(), 'the page shows the published fee').toBeVisible();
    await pickSlot(page, slot);
    await page.getByRole('button', { name: 'Continue' }).click();
    const sheet = page.getByRole('dialog', { name: 'Confirm your appointment' });
    await expect(sheet.getByText(`₹${fee}.00`)).toBeVisible();
    await sheet.getByRole('textbox', { name: 'Reason for the visit' }).fill('Fever for two days');
    await expect(sheet.getByRole('radio', { name: /^Pay online now/ })).toBeChecked();
    await sheet.getByRole('button', { name: 'Book appointment' }).click();
    // The patient is told on the screen that the appointment is booked and paid.
    await expect
      .soft(page.getByRole('heading', { name: 'Appointment booked' }).first(), 'the booking is confirmed on the screen')
      .toBeVisible({ timeout: 15_000 });
    await expect.soft(page.getByText('Payment received. Thank you.')).toBeVisible();
  });

  let appointment;
  await test.step('the appointment row is booked and paid, for the doctor, the slot and the fee', async () => {
    await expect
      .poll(() =>
        db.value(`select payment_status from scheduling.appointments where patient_id = :'id'`, { id: person.id }),
      )
      .toBe('PaidOnline');
    appointment = db.one(`select * from scheduling.appointments where patient_id = :'id'`, { id: person.id });
    await evidence('appointment.json', appointment);
    expect(['Booked', 'Confirmed']).toContain(appointment.status);
    expect(appointment.practitioner_id).toBe(doctor.id);
    expect(new Date(appointment.starts_at).getTime()).toBe(new Date(slot.startsAt).getTime());
    expect(appointment.channel).toBe('Portal');
    expect(Number(appointment.fee_amount)).toBe(fee);
    expect(Number(appointment.amount_paid)).toBe(fee);
    expect(appointment.payment_provider).toBe('simulator');
    expect(appointment.gateway_order_id).toBeTruthy();
    expect(appointment.gateway_payment_id).toBeTruthy();
    expect(appointment.paid_at).toBeTruthy();
    expect(appointment.reason).toBe('Fever for two days');
  });

  await test.step("the gateway captured the order for the fee, and the money is the patient's advance with a receipt", async () => {
    const order = db.one(`select * from integrations.simulator_transactions where external_id = :'id'`, {
      id: appointment.gateway_order_id,
    });
    await evidence('gateway-order.json', order);
    expect(order.status).toBe('Captured');
    expect(Number(order.amount)).toBe(fee);
    expect(order.currency).toBe('INR');
    expect(order.payment_id).toBe(appointment.gateway_payment_id);
    expect(order.reference).toBe(appointment.number);
    await expect
      .poll(() =>
        db.value(`select count(*) from billing.patient_advances where appointment_id = :'id'`, { id: appointment.id }),
      )
      .toBe(1);
    const advance = db.one(`select * from billing.patient_advances where appointment_id = :'id'`, {
      id: appointment.id,
    });
    expect(Number(advance.amount)).toBe(fee);
    expect(advance.gateway_payment_id).toBe(appointment.gateway_payment_id);
    expect(advance.patient_id).toBe(person.id);
    const receipt = db.one(`select * from billing.receipts where id = :'id'`, { id: advance.receipt_id });
    await evidence('receipt.json', receipt);
    expect(Number(receipt.amount)).toBe(fee);
    expect(receipt.source).toBe('PaymentGateway');
    expect(receipt.receipt_number).toBe(advance.receipt_number);
  });

  await test.step('the patient is sent the confirmation, by SMS and WhatsApp, in the outbox', async () => {
    const sent = db
      .outbox({ since: started })
      .filter((m) => m.payload.templateKey === 'appointment.confirmed' && m.payload.to === `+91${person.phone}`);
    await evidence('confirmations.json', sent);
    expect(sent.map((m) => m.type).sort()).toEqual(['notify.sms', 'notify.whatsapp']);
    for (const message of sent) {
      expect(message.payload.values.reference).toBe(appointment.number);
      expect(message.payload.values.doctor).toBe(doctor.display_name);
      expect(message.payload.values.time.replace(/^0/, '')).toBe(timeLabel(slot).toUpperCase());
    }
  });

  await test.step("the booking is on the audit trail as the patient's", async () => {
    const events = db
      .audit({ since: started, patientId: person.id })
      .filter((e) => e.entity_type === 'Appointment' || /appointment/i.test(e.action));
    await evidence('audit.json', events);
    expect(events.length, 'an audit event for the booking').toBeGreaterThan(0);
    expect(events.some((e) => e.user_name === `p91${person.phone}`)).toBe(true);
  });

  await test.step('the patient sees the appointment as paid, with the receipt of the online payment and its PDF', async () => {
    await page.goto(`/portal/appointments/${appointment.id}`);
    await expect(page.getByRole('heading', { name: doctor.display_name })).toBeVisible();
    await expect(page.getByText('Paid online').first()).toBeVisible();
    await expect(page.getByText(appointment.number).first()).toBeVisible();
    // PP-02 (SRS revision 2.4): the receipt of money paid online before any bill, on the appointment's page, from the
    // counter's receipt number series and with the gateway's payment reference.
    const advance = db.one(
      `select receipt_id, receipt_number, gateway_payment_id from billing.patient_advances where appointment_id = :'id'`,
      { id: appointment.id },
    );
    const amount = new Intl.NumberFormat('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(fee);
    const receipt = page.getByRole('region', { name: 'Payment receipt' });
    await expect(receipt).toContainText(advance.receipt_number);
    await expect(receipt).toContainText(`₹${amount}`);
    await expect(receipt).toContainText(advance.gateway_payment_id);
    // The server makes the PDF (ADR-009): the portal fetches it with the patient's token and saves it from a blob, so
    // the proof is the server's answer for this receipt, not the download's address.
    const pdfPath = `/api/v1/portal/receipts/${advance.receipt_id}/pdf`;
    const served = page.waitForResponse((r) => new URL(r.url()).pathname === pdfPath);
    const pdf = await capturePdf(page, () =>
      receipt.getByRole('button', { name: `Download PDF of receipt ${advance.receipt_number}` }).click(),
    );
    const response = await served;
    await evidence('receipt.txt', pdf.text);
    expect(response.status()).toBe(200);
    expect(response.headers()['content-type']).toContain('application/pdf');
    expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
    expect(pdf.text).toContain(advance.receipt_number);
    expect(pdf.text).toContain(amount);
    expect(pdf.text).toContain(advance.gateway_payment_id);
    expect(pdf.text).toContain(appointment.number);
    expect(pdf.text).toContain(person.uhid);

    // Under Bills, among the patient's online payments, with the same PDF.
    await page.goto('/portal/bills');
    const payments = page.getByRole('region', { name: 'Online payments' });
    await expect(payments).toContainText(advance.receipt_number);
    await expect(payments).toContainText(`₹${amount}`);
    const listedServed = page.waitForResponse((r) => new URL(r.url()).pathname === pdfPath);
    const listed = await capturePdf(page, () =>
      payments.getByRole('button', { name: `Download PDF of receipt ${advance.receipt_number}` }).click(),
    );
    expect((await listedServed).status()).toBe(200);
    expect(listed.text).toContain(advance.receipt_number);
    expect(listed.text).toContain(advance.gateway_payment_id);
    await evidence('receipt-in-portal.json', {
      receiptNumber: advance.receipt_number,
      pdf: pdfPath,
      contentType: response.headers()['content-type'],
    });
  });

  await test.step('the front office sees the booking as paid in the appointment list', async () => {
    const desk = await staff('frontoffice');
    await desk.goto(`/scheduling?date=${slot.date}&q=${person.uhid}`);
    const row = desk.getByRole('row', { name: new RegExp(person.first) });
    await expect(row).toBeVisible();
    await expect(row).toContainText('Paid online');
    await expect(row).toContainText(person.uhid);
    await expect(row).toContainText(doctor.display_name);
    expect(istDate(appointment.starts_at)).toBe(slot.date);
  });
});

test('PP-03: rescheduling a paid booking moves it, frees the old slot and keeps the payment; cancelling refunds it', async ({
  api,
  patient,
  db,
  clock,
}) => {
  const frontoffice = await api('frontoffice');
  const person = await registerPatientApi(frontoffice);
  const other = await registerPatientApi(frontoffice);
  await ensureTrainingGateway(api);
  const doctor = await bookableDoctor(db);
  const slots = await stripSlots(api, doctor.id);
  const [first, second] = [slots[8], slots[12]];
  const fee = Number(
    db.value(`select consultation_fee_new from org.practitioners where id = :'id'`, { id: doctor.id }),
  );
  let page;
  let booked;
  const started = await clock.now();

  await test.step('arranged: the patient has a booking paid online', async () => {
    page = await patient(person.phone);
    await confirmWithUhid(page, person.uhid);
    booked = await bookAndPayOnPortal(page, db, person, doctor, first);
    expect(Number(booked.amount_paid)).toBe(fee);
  });

  let moved;
  await test.step('the patient changes the time on the portal', async () => {
    await page.goto(`/portal/appointments/${booked.id}`);
    await page.getByRole('link', { name: 'Change time' }).click();
    await expect(page.getByRole('heading', { name: 'Choose a new time' })).toBeVisible();
    await pickSlot(page, second);
    await page.getByRole('button', { name: 'Move appointment' }).click();
    await page.locator('[role=dialog], [role=alertdialog]').getByRole('button', { name: 'Move appointment' }).click();
    await expect(page.getByText('Your appointment has been moved.').first()).toBeVisible();
    moved = db.one(`select * from scheduling.appointments where rescheduled_from_id = :'id'`, { id: booked.id });
    await evidence('moved.json', moved);
  });

  await test.step('the booking moved: the old one is closed, the new one holds the slot and the payment', async () => {
    const old = db.one(`select * from scheduling.appointments where id = :'id'`, { id: booked.id });
    expect(old.status).toBe('Rescheduled');
    expect(old.rescheduled_to_id).toBe(moved.id);
    expect(new Date(moved.starts_at).getTime()).toBe(new Date(second.startsAt).getTime());
    expect(moved.practitioner_id).toBe(doctor.id);
    expect(['Booked', 'Confirmed']).toContain(moved.status);
    expect(moved.payment_status).toBe('PaidOnline');
    expect(Number(moved.amount_paid)).toBe(fee);
    expect(moved.gateway_payment_id).toBe(booked.gateway_payment_id);
    expect(
      db.value(`select count(*) from billing.refunds where patient_id = :'id'`, { id: person.id }),
      'moving a booking refunds nothing: the payment goes with it',
    ).toBe(0);
    // The patient is sent the new time (the toast says so): a confirmation for the new booking, with the new time.
    const sent = db
      .outbox({ since: started })
      .filter((m) => m.payload.to === `+91${person.phone}` && m.payload.values?.reference === moved.number);
    await evidence('reschedule-messages.json', sent);
    expect(sent.length, 'the new time is sent to the patient').toBeGreaterThan(0);
    for (const message of sent) {
      expect(message.payload.values.doctor).toBe(doctor.display_name);
      expect(message.payload.values.time.replace(/^0/, '')).toBe(timeLabel(second).toUpperCase());
    }
  });

  await test.step('the old slot is free for another patient, who can book it', async () => {
    const free = await futureSlots(api, doctor.id, { lead: 3 });
    expect(free.some((s) => s.startsAt === first.startsAt && s.available > 0)).toBe(true);
    const booking = await frontoffice.post('/api/v1/scheduling/appointments', {
      patientId: other.id,
      practitionerId: doctor.id,
      startsAt: first.startsAt,
      channel: 'Phone',
      visitType: 'New',
      isTelehealth: false,
      reason: 'Cough',
      notes: null,
    });
    expect(booking.id).toBeTruthy();
  });

  await test.step('the patient cancels the paid booking and is told it will be refunded', async () => {
    await page.goto(`/portal/appointments/${moved.id}`);
    await page.getByRole('button', { name: 'Cancel appointment' }).click();
    await page.locator('[role=dialog], [role=alertdialog]').getByRole('textbox').fill('Cannot attend');
    await page.locator('[role=dialog], [role=alertdialog]').getByRole('button', { name: 'Yes, cancel it' }).click();
    await expect(page.getByText('Your appointment has been cancelled.').first()).toBeVisible();
  });

  let refund;
  await test.step('the booking is cancelled and a refund of the whole fee is asked for the advance', async () => {
    const cancelled = db.one(`select * from scheduling.appointments where id = :'id'`, { id: moved.id });
    expect(cancelled.status).toBe('Cancelled');
    expect(cancelled.cancelled_by).toBe('Patient');
    expect(cancelled.cancel_reason).toBe('Cannot attend');
    await expect
      .poll(() => db.value(`select count(*) from billing.refunds where patient_id = :'id'`, { id: person.id }), {
        timeout: 20_000,
      })
      .toBe(1);
    refund = db.one(`select * from billing.refunds where patient_id = :'id'`, { id: person.id });
    await evidence('refund-asked.json', refund);
    const advance = db.one(`select * from billing.patient_advances where appointment_id = :'id'`, { id: booked.id });
    expect(refund.purpose).toBe('Advance');
    expect(refund.advance_id).toBe(advance.id);
    expect(Number(refund.amount)).toBe(fee);
    expect(refund.status).toBe('Requested');
    const messages = db
      .outbox({ since: started })
      .filter((m) => m.payload.to === `+91${person.phone}` && m.payload.templateKey === 'appointment.cancelled');
    await evidence('cancel-messages.json', messages);
    expect(messages.map((m) => m.type).sort(), 'the patient is told by SMS and WhatsApp').toEqual([
      'notify.sms',
      'notify.whatsapp',
    ]);
    expect(messages[0].payload.values.reference).toBe(moved.number);
    const slotNow = await futureSlots(api, doctor.id, { lead: 3 });
    expect(
      slotNow.some((s) => s.startsAt === second.startsAt && s.available > 0),
      'the cancelled slot is free',
    ).toBe(true);
  });

  await test.step('the refund is approved and paid back through the gateway, which refunds the fee', async () => {
    const approver = await api('hospitaladmin');
    const asked = await approver.get(`/api/v1/billing/refunds/${refund.id}`);
    await approver.post(`/api/v1/billing/refunds/${refund.id}/approve`, { remarks: null, version: asked.version });
    const billing = await api('billing');
    const approved = await billing.get(`/api/v1/billing/refunds/${refund.id}`);
    await billing.post(`/api/v1/billing/refunds/${refund.id}/pay`, { mode: 'PaymentGateway', reference: null });
    const paid = db.one(`select * from billing.refunds where id = :'id'`, { id: refund.id });
    const order = db.one(`select * from integrations.simulator_transactions where external_id = :'id'`, {
      id: moved.gateway_order_id,
    });
    await evidence('refund-paid.json', { approved, paid, order });
    expect(paid.status).toBe('Paid');
    expect(paid.gateway_refund_id).toBeTruthy();
    expect(Number(order.refunded_amount), 'the gateway refunded the fee').toBe(fee);
    expect(order.status).toBe('Refunded');
  });

  await test.step('the portal shows the patient the refund', async () => {
    await page.goto('/portal/bills');
    const number = db.value(`select refund_number from billing.refunds where id = :'id'`, { id: refund.id });
    await expect(page.getByRole('heading', { name: 'Refunds' })).toBeVisible();
    await expect(page.getByText(`Refund ${number}`)).toBeVisible();
    await expect(page.getByText('Unused advance payment').first()).toBeVisible();
    await expect(page.getByText(`₹${fee}`).first()).toBeVisible();
  });
});
