import type { TaskListItem, TatSummary } from '@/modules/tasks/api';
import { paged, type FakeAnswers } from '../fakeApi';

// Tasks: the user's own tasks and role queues, and the turnaround of each kind of task.

const now = Date.now();
const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();

const VITALS: TaskListItem = {
  id: '0192a000-0000-7000-8000-00000000b001',
  typeCode: 'opd.vitals',
  title: 'Record vitals',
  priority: 'Normal',
  status: 'Open',
  assigneeUserId: null,
  assigneeName: null,
  assigneeRole: 'Nurse',
  departmentId: null,
  patientId: '0192a000-0000-7000-8000-000000000001',
  uhid: 'NH26000789',
  patientName: 'Asha Devi',
  sourceModule: 'patients.visit',
  sourceReference: '0192a000-0000-7000-8000-00000000c001',
  openedAt: minutesAgo(20),
  dueAt: minutesAgo(5),
  isOverdue: true,
  escalationLevel: 1,
};

const TAT: TatSummary = {
  from: '2026-11-29',
  to: '2026-12-05',
  types: [
    {
      typeCode: 'opd.vitals',
      title: 'Record vitals',
      count: 42,
      averageMinutes: 9,
      medianMinutes: 7,
      p90Minutes: 18,
      averageWaitMinutes: 6,
      late: 3,
    },
  ],
};

export const ANSWERS: FakeAnswers = {
  'GET /api/v1/tasks/mine': paged([VITALS]),
  'GET /api/v1/tasks/queues': paged([VITALS]),
  'GET /api/v1/tasks': paged([VITALS]),
  'GET /api/v1/tasks/tat': TAT,
  'GET /api/v1/tasks/types': [{ code: 'opd.vitals', title: 'Record vitals', defaultRole: 'Nurse', slaMinutes: 15 }],
};
