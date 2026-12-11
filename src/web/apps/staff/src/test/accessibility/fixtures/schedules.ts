import type { ScheduleDto } from '@/modules/scheduling/api';
import type { FakeAnswers } from '../../fakeApi';
import { DOCTORS, OPD } from './frontOffice';

// The doctor schedules screen with canned data: a doctor's week of OPD sessions, with a room and a video session, each
// the length a card shows on a busy week.

const FACILITY_ID = '0192a000-0000-7000-8000-000000000f01';

const session = (n: number, overrides: Partial<ScheduleDto>): ScheduleDto => ({
  id: `0192a000-0000-7000-8000-00000000c1${n.toString().padStart(2, '0')}`,
  facilityId: FACILITY_ID,
  practitionerId: DOCTORS[0]!.id,
  practitionerName: DOCTORS[0]!.name,
  departmentId: OPD.id,
  departmentName: OPD.name,
  weekday: 'Monday',
  startTime: '09:00:00',
  endTime: '13:00:00',
  slotMinutes: 15,
  capacityPerSlot: 1,
  slotsPerSession: 16,
  mode: 'InPerson',
  room: 'OPD-06',
  effectiveFrom: '2026-01-01',
  effectiveTo: null,
  isActive: true,
  notes: null,
  version: 1,
  ...overrides,
});

const SESSIONS: ScheduleDto[] = [
  session(1, { weekday: 'Monday' }),
  session(2, { weekday: 'Tuesday', room: 'OPD-03', mode: 'Both' }),
  session(3, { weekday: 'Wednesday', startTime: '16:00:00', endTime: '19:00:00', slotsPerSession: 12 }),
  session(4, { weekday: 'Thursday', mode: 'Telehealth', room: null }),
  session(5, { weekday: 'Friday', startTime: '10:00:00', endTime: '12:30:00', slotsPerSession: 10, room: 'OPD-11' }),
];

export const SCHEDULES_ANSWERS: FakeAnswers = {
  'GET /api/v1/masters/lookups/departments': [OPD],
  'GET /api/v1/masters/lookups/practitioners': DOCTORS,
  'GET /api/v1/scheduling/schedules': SESSIONS,
  'GET /api/v1/scheduling/exceptions': [],
  'GET /api/v1/scheduling/schedules/stranded': [],
};
