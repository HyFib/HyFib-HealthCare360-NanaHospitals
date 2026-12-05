import { evidence, expect, istAt, istDate, test } from '../../lib/fixtures.mjs';
import { doctorProfile, openVisit, registerPatient } from './helpers.mjs';

// Midnight edges. The hospital's day is the IST day: a visit at 23:58 belongs to that date, one at 00:02 to the next.
// The clock only moves forward, so this file runs last and on its own.

test('midnight: visits at 23:58 and 00:02 IST belong to their own hospital day, with their own numbers', async ({
  api,
  clock,
  db,
}) => {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const profile = await doctorProfile(doctor, frontoffice);
  const now = await clock.now();
  const evening = istAt(now, 1, '23:58');
  await clock.moveTo(evening);
  const eveningDate = istDate(evening);

  const patient = await registerPatient(await api('frontoffice'), {});
  const first = await openVisit(await api('frontoffice'), patient.id, profile);

  await clock.moveTo(new Date(evening.getTime() + 4 * 60_000));
  const second = await openVisit(await api('frontoffice'), patient.id, profile);

  const rows = db.rows(
    `select id, visit_number, visit_date::text as visit_date from patients.visits where patient_id = :'p' order by visited_at`,
    { p: patient.id },
  );
  await evidence('visits.json', { eveningDate, rows, first: first.visitNumber, second: second.visitNumber });
  expect(rows).toHaveLength(2);
  expect(rows[0].visit_date).toBe(eveningDate);
  const next = new Date(`${eveningDate}T00:00:00Z`);
  next.setUTCDate(next.getUTCDate() + 1);
  expect(rows[1].visit_date).toBe(next.toISOString().slice(0, 10));
  expect(rows[1].visit_number).not.toBe(rows[0].visit_number);
});
