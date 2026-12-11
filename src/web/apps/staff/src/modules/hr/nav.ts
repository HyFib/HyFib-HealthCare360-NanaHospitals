/** Tabs between the sibling screens of each HR area (rendered with SubNav). */
import { BALANCE_VIEWERS, OVERTIME_VIEWERS, HR_PERMISSIONS as P, PAYROLL_VIEWERS, ROSTER_VIEWERS } from './labels';
import type { SubNavItem } from './shared/SubNav';

export const ATTENDANCE_NAV: SubNavItem[] = [
  { label: 'Today', to: '/hr/attendance/today', permission: P.attendanceManage },
  { label: 'Daily sheet', to: '/hr/attendance', permission: P.attendanceManage },
  { label: 'Month summary', to: '/hr/attendance/summary', permission: P.attendanceManage },
  { label: 'Corrections', to: '/hr/attendance/regularisations', permission: P.attendanceManage },
  { label: 'Punches', to: '/hr/attendance/punches', permission: P.attendanceManage },
  { label: 'Terminals', to: '/hr/devices', permission: P.attendanceManage },
];

export const LEAVE_NAV: SubNavItem[] = [
  { label: 'Requests', to: '/hr/leave', permission: P.leaveApprove },
  { label: 'Balances', to: '/hr/leave/balances', permission: BALANCE_VIEWERS },
  { label: 'Holidays', to: '/hr/leave/holidays', permission: [P.attendanceManage, P.leaveApprove] },
  { label: 'Leave types', to: '/hr/leave/types', permission: [P.employeesRead, P.employeesManage, P.leaveApprove] },
];

export const PAYROLL_NAV: SubNavItem[] = [
  { label: 'Payroll runs', to: '/hr/payroll', permission: PAYROLL_VIEWERS },
  { label: 'Pay heads', to: '/hr/payroll/components', permission: PAYROLL_VIEWERS },
  { label: 'Professional tax', to: '/hr/payroll/professional-tax', permission: PAYROLL_VIEWERS },
  { label: 'PF and ESI rates', to: '/hr/payroll/statutory-rates', permission: PAYROLL_VIEWERS },
  { label: 'Minimum wages', to: '/hr/payroll/minimum-wages', permission: PAYROLL_VIEWERS },
  { label: 'Overtime terms', to: '/hr/payroll/overtime-policy', permission: PAYROLL_VIEWERS },
];

export const ROSTER_NAV: SubNavItem[] = [
  { label: 'Month board', to: '/hr/roster', permission: ROSTER_VIEWERS },
  { label: 'Swap requests', to: '/hr/roster-swaps', permission: P.rosterManage },
  { label: 'Rules, coverage and rotations', to: '/hr/roster-setup', permission: P.rosterManage },
];

export const SELF_NAV: SubNavItem[] = [
  { label: 'Overview', to: '/hr/me', permission: P.self },
  { label: 'My roster', to: '/hr/me/roster', permission: P.self },
  { label: 'Leave', to: '/hr/me/leave', permission: P.self },
  { label: 'Attendance', to: '/hr/me/attendance', permission: P.self },
  { label: 'Overtime', to: '/hr/me/overtime', permission: P.self },
  { label: 'Payslips', to: '/hr/me/payslips', permission: P.self },
];

/** Added to SELF_NAV for reporting managers. */
export const TEAM_NAV_ITEM: SubNavItem = { label: 'My team', to: '/hr/me/team', permission: P.self };

/** Between the overtime queues (tabs inside the first screen) and the month's reconciliation. */
export const OVERTIME_NAV: SubNavItem[] = [
  { label: 'Requests', to: '/hr/overtime', permission: OVERTIME_VIEWERS },
  { label: 'Reconciliation', to: '/hr/overtime/reconciliation', permission: P.attendanceManage },
];
