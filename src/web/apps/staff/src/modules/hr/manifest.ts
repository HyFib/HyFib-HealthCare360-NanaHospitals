import { CalendarPersonRegular, ClockAlarmRegular, PeopleTeamRegular } from '@fluentui/react-icons';
import type { ModuleManifest } from '@/lib/modules';
import {
  BALANCE_VIEWERS,
  CREDENTIAL_VIEWERS,
  HOLIDAY_VIEWERS,
  HR_PERMISSIONS as P,
  HR_STAFF,
  OVERTIME_VIEWERS,
  PAYROLL_VIEWERS,
  ROSTER_VIEWERS,
} from './labels';
import { PendingApprovalsWidget } from './widgets';

const manifest: ModuleManifest = {
  id: 'hr',
  title: 'Human resources',
  section: 'people',
  icon: PeopleTeamRegular,
  order: 10,
  links: [
    {
      label: 'My HR',
      to: '/hr/me',
      permission: P.self,
      keywords: ['self service', 'my leave', 'payslip', 'my roster', 'duty'],
    },
    { label: 'HR overview', to: '/hr', permission: HR_STAFF, keywords: ['dashboard', 'headcount', 'hrms'] },
    {
      label: 'Employees',
      to: '/hr/employees',
      permission: P.employeesRead,
      keywords: ['staff', 'employee master', 'joining', 'separation'],
    },
    {
      label: 'Duty roster',
      to: '/hr/roster',
      permission: ROSTER_VIEWERS,
      keywords: ['shift', 'rota', 'schedule', 'duty'],
    },
    { label: 'Shifts', to: '/hr/shifts', permission: P.rosterManage, keywords: ['shift timings', 'night shift'] },
    {
      label: 'Roster swap requests',
      to: '/hr/roster-swaps',
      permission: P.rosterManage,
      keywords: ['swap', 'shift change', 'duty change request'],
    },
    {
      label: 'Roster rules and coverage',
      to: '/hr/roster-setup',
      permission: P.rosterManage,
      keywords: ['rest hours', 'working hours', 'coverage minimum', 'rotation', 'shift pattern'],
    },
    {
      label: 'My roster',
      to: '/hr/me/roster',
      permission: P.self,
      keywords: ['my duty', 'my shifts', 'swap my shift'],
    },
    {
      label: 'Attendance',
      to: '/hr/attendance',
      permission: P.attendanceManage,
      keywords: ['biometric', 'punch', 'present', 'absent', 'regularisation'],
    },
    {
      label: 'Overtime',
      to: '/hr/overtime',
      permission: OVERTIME_VIEWERS,
      keywords: ['overtime', 'ot', 'extra hours', 'camp', 'call-in'],
    },
    {
      label: 'My overtime',
      to: '/hr/me/overtime',
      permission: P.self,
      keywords: ['apply overtime', 'ot-in', 'ot-out', 'extra hours', 'camp', 'call-in'],
    },
    {
      label: 'Leave',
      to: '/hr/leave',
      permission: [P.leaveApprove, ...BALANCE_VIEWERS, ...HOLIDAY_VIEWERS.filter((p) => p !== P.self)],
      keywords: ['leave approval', 'holidays', 'balance'],
    },
    {
      label: 'Payroll',
      to: '/hr/payroll',
      permission: PAYROLL_VIEWERS,
      keywords: ['salary', 'payslip', 'pf', 'esi', 'professional tax', 'bank file'],
    },
    {
      label: 'Credentials and licences',
      to: '/hr/credentials',
      permission: CREDENTIAL_VIEWERS,
      keywords: ['registration', 'bls', 'acls', 'nursing council', 'expiry'],
    },
    {
      label: 'Designations',
      to: '/hr/designations',
      permission: [P.employeesRead, P.employeesManage],
      keywords: ['grade', 'post'],
    },
    {
      label: 'Attendance terminals',
      to: '/hr/devices',
      permission: P.attendanceManage,
      keywords: ['biometric device', 'zkteco', 'fingerprint'],
    },
  ],
  quickActions: [
    {
      label: 'Apply for leave',
      to: '/hr/me/apply-leave',
      permission: P.self,
      icon: CalendarPersonRegular,
      description: 'See your balance and send a request',
    },
    {
      label: 'Apply for overtime',
      to: '/hr/me/overtime',
      permission: P.self,
      icon: ClockAlarmRegular,
      description: 'Send the day and hours for approval',
    },
  ],
  widgets: [
    {
      id: 'hr-pending-approvals',
      permission: [P.leaveApprove, P.attendanceManage, P.overtimeOperations, P.overtimeApprove, P.self],
      span: 2,
      order: 70,
      component: PendingApprovalsWidget,
    },
  ],
};

export default manifest;
