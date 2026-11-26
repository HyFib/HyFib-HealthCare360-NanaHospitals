// The committed content (content/build.mjs writes it): consistent with itself, and with nothing personal in it.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));
const modules = content('modules.json');
const quiz = content('quiz.json');
const roles = content('roles.json');
const departments = content('departments.json');
const byId = new Map(modules.map((m) => [m.id, m]));

test('35 modules, the shared ones first and then by wave, each with its chapters and step times', () => {
  assert.equal(modules.length, 35);
  const rank = (m) => (m.role === '*' ? 0 : 1) * 100 + m.wave;
  assert.deepEqual(
    modules.map(rank),
    modules.map(rank).sort((a, b) => a - b),
  );
  for (const m of modules) {
    assert.ok(m.seconds > 60, m.id);
    assert.equal(m.chapters[0].start, 0, m.id);
    const steps = Object.entries(m.steps);
    assert.ok(steps.length > 5, m.id);
    for (const [step, at] of steps) {
      assert.match(step, /^s\d{3}$/);
      assert.ok(at > 0 && at < m.seconds, `${m.id} ${step}`);
    }
  }
});

test('every module has a bank of 8 questions, each pointing at a step with a time and an objective it has', () => {
  assert.deepEqual(Object.keys(quiz).sort(), [...byId.keys()].sort());
  for (const [id, questions] of Object.entries(quiz)) {
    const m = byId.get(id);
    assert.equal(questions.length, 8, id);
    for (const q of questions) {
      assert.ok(q.step in m.steps, `${q.id}: ${q.step}`);
      assert.ok(q.objective >= 1 && q.objective <= m.objectives.length, q.id);
      assert.equal(q.options.length, 4, q.id);
      assert.ok(q.answer >= 0 && q.answer <= 3, q.id);
      assert.ok(q.why.length > 10, q.id);
    }
    for (let o = 1; o <= m.objectives.length; o++)
      assert.ok(
        questions.some((q) => q.objective === o),
        `${id}: objective ${o}`,
      );
  }
});

test('the departments, as the hospital is to confirm them, name roles that each have a video of their own', () => {
  assert.equal(Object.keys(departments).length, 34);
  assert.deepEqual(departments, {
    OP: ['Nurse'],
    IP: ['Nurse'],
    ICU: ['Nurse'],
    ER: ['Nurse'],
    OT: ['OtCoordinator', 'Nurse'],
    DOCTORS: ['Doctor'],
    LAB: ['LabTechnician'],
    PATHOLOGY: ['Pathologist'],
    RADIOLOGY: ['Radiographer'],
    CARDIOLOGY: ['CardiologyTechnician'],
    'BLOOD BANK': ['BloodBankOfficer'],
    DIALYSIS: ['DialysisTechnician'],
    PHYSIOTHERAPY: ['Physiotherapist'],
    DIETARY: ['Dietitian'],
    PHARMACY: ['Pharmacist'],
    STORES: ['StoreKeeper'],
    PURCHASE: ['PurchaseOfficer'],
    RECEPTION: ['FrontOffice'],
    RECEPTIONIST: ['FrontOffice'],
    BILLING: ['Billing'],
    'CASH COUNTER': ['Cashier'],
    INSURANCE: ['InsuranceDesk'],
    ACCOUNTS: ['Accountant'],
    ACCOUNTANT: ['Accountant'],
    HR: ['HrManager'],
    MRD: ['MrdOfficer'],
    QUALITY: ['QualityManager'],
    CSSD: ['CssdTechnician'],
    BIOMEDICAL: ['BiomedicalEngineer'],
    CANTEEN: ['CanteenManager'],
    CRM: ['CrmExecutive'],
    MIS: ['MisAnalyst'],
    ADMINISTRATION: ['HospitalAdmin'],
    IT: ['SuperAdmin'],
  });
  for (const list of Object.values(departments)) {
    for (const role of list)
      assert.ok(
        roles[role].some((id) => byId.get(id).role === role),
        role,
      );
  }
});

test('each staff role starts with the shared videos, and the patient has only the portal video', () => {
  for (const [role, ids] of Object.entries(roles)) {
    // The shared videos are about the staff application: a patient is not given them (training/pipeline/paths.mjs).
    if (role === 'Patient') assert.deepEqual(ids, ['w7-patient-portal']);
    else assert.deepEqual(ids.slice(0, 2), ['00-getting-started', '01-everyday-tools'], role);
    assert.ok(
      ids.every((id) => byId.has(id)),
      role,
    );
  }
});
