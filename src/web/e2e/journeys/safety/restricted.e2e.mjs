import { evidence, expect, test, uniquePhone } from '../../lib/fixtures.mjs';
import { openConsultation, registerPatient, uniqueName } from './helpers.mjs';

// EHR-07 (break-the-glass), TRACEABILITY R-3 (restricted names in search show initials only, unless the user may open
// the record) and R-4 (sensitive categories).

/** The restricted patient the front office registers through the registration screen. */
async function registerRestrictedThroughTheScreen(page, db) {
  const firstName = uniqueName('Vi');
  const lastName = uniqueName('Ro');
  const phone = uniquePhone();
  await page.goto('/patients/register');
  await page.getByLabel('First name').fill(firstName);
  await page.getByLabel('Last name / surname').fill(lastName);
  await page.getByRole('radio', { name: 'Female' }).check();
  await page.getByRole('radio', { name: 'Age only' }).check();
  await page.getByRole('spinbutton', { name: 'Years' }).fill('41');
  await page.getByLabel('Mobile number').fill(phone);
  await page.getByRole('switch', { name: /Restricted record/ }).check();
  await page.getByRole('button', { name: 'Register and issue UHID' }).click();
  await expect
    .poll(() => db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` }))
    .toBe(1);
  const row = db.one(`select id, uhid, full_name, is_vip from patients.patients where phone = :'phone'`, {
    phone: `+91${phone}`,
  });
  return { ...row, firstName, lastName, phone };
}

test('EHR-07, R-3: a restricted patient shows initials only to staff who may not open the record, and the chart opens only through break-the-glass with a reason, which is audited', async ({
  staff,
  db,
  clock,
}) => {
  const started = await clock.now();
  const frontoffice = await staff('frontoffice');
  const patient = await test.step('the front office registers a restricted record through the screen', async () => {
    const made = await registerRestrictedThroughTheScreen(frontoffice, db);
    await evidence('patient.json', made);
    expect(made.is_vip).toBe(true);
    return made;
  });

  await test.step("another user's search shows the name masked to initials (R-3)", async () => {
    const nurse = await staff('nurse');
    await nurse.goto('/patients');
    await nurse.getByRole('searchbox', { name: 'Search patients' }).fill(patient.uhid);
    const row = nurse.getByRole('row').filter({ hasText: patient.uhid });
    await expect(row).toBeVisible({ timeout: 30_000 });
    const initials = `${patient.firstName[0].toUpperCase()}. ${patient.lastName[0].toUpperCase()}. (restricted)`;
    await expect(row).toContainText(initials);
    await expect(row).not.toContainText(patient.firstName);
    await expect(row).not.toContainText(patient.lastName);
    await expect(row).not.toContainText(patient.phone);
  });

  const doctor = await staff('doctor');
  await test.step('the doctor who may not open the record is stopped at the chart and asked for an emergency-access reason', async () => {
    await doctor.goto(`/emr/patients/${patient.id}`);
    await expect(doctor.getByText("Access to this patient's clinical record is restricted")).toBeVisible({
      timeout: 30_000,
    });
    await expect(doctor.getByText(patient.firstName)).toHaveCount(0);
    const reason = doctor.getByRole('textbox', { name: /Reason for emergency access/ });
    await reason.fill('too short');
    await expect(doctor.getByRole('button', { name: 'Request emergency access' })).toBeDisabled();
    expect(
      db.value(`select count(*) from patients.break_glass_grants where patient_id = :'p'`, { p: patient.id }),
    ).toBe(0);
  });

  await test.step('with a reason the chart opens, time-limited, and the access is audited with who, why and which patient', async () => {
    const reason = 'Unconscious in casualty, needs allergy history';
    await doctor.getByRole('textbox', { name: /Reason for emergency access/ }).fill(reason);
    await doctor.getByRole('button', { name: 'Request emergency access' }).click();
    await expect(doctor.getByText(patient.firstName).first()).toBeVisible({ timeout: 30_000 });
    const grant = db.one(
      `select user_id, granted_at, expires_at from patients.break_glass_grants where patient_id = :'p'`,
      { p: patient.id },
    );
    await evidence('grant.json', grant);
    expect(grant).toBeTruthy();
    expect(new Date(grant.expires_at).getTime()).toBeGreaterThan(new Date(grant.granted_at).getTime());
    const events = db.audit({ since: started, action: 'patient.break_glass', patientId: patient.id });
    await evidence('audit.json', events);
    expect(events).toHaveLength(1);
    expect(events[0].user_name).toBe('doctor');
    expect(events[0].summary).toContain(reason);
    expect(events[0].severity).toMatch(/critical/i);
  });

  await test.step('the hospital administrator, who may open restricted records, sees the name and needs no break-the-glass', async () => {
    const admin = await staff('hospitaladmin');
    await admin.goto('/patients');
    await admin.getByRole('searchbox', { name: 'Search patients' }).fill(patient.uhid);
    await expect(admin.getByRole('row').filter({ hasText: patient.uhid })).toContainText(patient.firstName, {
      timeout: 30_000,
    });
    expect(db.audit({ since: started, action: 'patient.break_glass', patientId: patient.id })).toHaveLength(1);
  });
});

test('EHR-07: staff who hold no emergency-access permission are refused the restricted chart and cannot ask for it', async ({
  api,
  staff,
  db,
}) => {
  const frontofficeApi = await api('frontoffice');
  const patient = await registerPatient(frontofficeApi, { extra: { isVip: true } });
  const billing = await staff('billing');
  await billing.goto(`/emr/patients/${patient.id}`);
  await expect(billing.getByText('You do not have permission for this action').first()).toBeVisible({
    timeout: 30_000,
  });
  await expect(billing.getByRole('button', { name: 'Request emergency access' })).toHaveCount(0);
  await expect(billing.getByText(patient.firstName)).toHaveCount(0);
  const refused = await (
    await api('billing')
  ).fetch('POST', `/api/v1/patients/${patient.id}/break-glass`, {
    reason: 'I would like to look at this record please',
  });
  expect(refused.status()).toBe(403);
  expect(db.value(`select count(*) from patients.break_glass_grants where patient_id = :'p'`, { p: patient.id })).toBe(
    0,
  );
});

test('R-4: a record put in the MTP category is withheld from clinicians who lack that category (the doctor who set it included) and opens only through break-the-glass, and the change is audited', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const frontofficeApi = await api('frontoffice');
  const doctorApi = await api('doctor');
  const { patient: category } = await openConsultation({ frontoffice: frontofficeApi, doctor: doctorApi });
  const { patient: ordinary } = await openConsultation({ frontoffice: frontofficeApi, doctor: doctorApi });
  const started = await clock.now();

  const doctor = await staff('doctor');
  await test.step('the doctor puts the record in the MTP category with a reason, on the patient screen', async () => {
    await doctor.goto(`/patients/${category.id}`);
    await doctor.getByRole('button', { name: 'Change categories' }).click();
    await doctor.getByRole('checkbox', { name: /Termination of pregnancy/i }).check();
    await doctor.getByRole('textbox', { name: /Reason/ }).fill('Termination of pregnancy, confidentiality required');
    await doctor.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(doctor.getByText(/Sensitive: .*Termination of pregnancy/i)).toBeVisible({ timeout: 30_000 });
    expect(
      Number(db.value(`select sensitive_categories from patients.patients where id = :'p'`, { p: category.id })),
    ).toBeGreaterThan(0);
    const events = db.audit({ since: started, patientId: category.id }).filter((e) => /sensitive/i.test(e.action));
    await evidence('audit.json', events);
    expect(events.length).toBeGreaterThan(0);
    expect(events[0].user_name).toBe('doctor');
  });

  await test.step('the same doctor opens an ordinary patient but not this one: the category, not the role, withholds the chart', async () => {
    const ok = await doctorApi.fetch('GET', `/api/v1/emr/patients/${ordinary.id}/summary`);
    expect(ok.status()).toBe(200);
    const refused = await doctorApi.fetch('GET', `/api/v1/emr/patients/${category.id}/summary`);
    expect(refused.status()).toBe(403);
    await doctor.goto(`/emr/patients/${category.id}`);
    await expect(doctor.getByText("Access to this patient's clinical record is restricted")).toBeVisible({
      timeout: 30_000,
    });
    await expect(doctor.getByRole('textbox', { name: /Reason for emergency access/ })).toBeVisible();
  });

  await test.step('after break-the-glass with a reason the chart opens, and the access is audited', async () => {
    await doctor
      .getByRole('textbox', { name: /Reason for emergency access/ })
      .fill('Patient in casualty needs the history now');
    await doctor.getByRole('button', { name: 'Request emergency access' }).click();
    await expect(doctor.getByText(category.firstName).first()).toBeVisible({ timeout: 30_000 });
    const events = db.audit({ since: started, action: 'patient.break_glass', patientId: category.id });
    expect(events).toHaveLength(1);
    expect(events[0].user_name).toBe('doctor');
  });
});
