/** HR enums exactly as the server sends them (strings), with the plain words shown on screen. */

export const HR_PERMISSIONS = {
  employeesRead: 'hr.employees.read',
  employeesManage: 'hr.employees.manage',
  attendanceManage: 'hr.attendance.manage',
  rosterManage: 'hr.roster.manage',
  leaveApprove: 'hr.leave.approve',
  payrollProcess: 'hr.payroll.process',
  payrollApprove: 'hr.payroll.approve',
  credentialsManage: 'hr.credentials.manage',
  overtimeOperations: 'hr.overtime.operations',
  overtimeApprove: 'hr.overtime.approve',
  self: 'hr.self',
} as const;

const P = HR_PERMISSIONS;

/** Anyone who works in the HR back office (the /hr overview). */
export const HR_STAFF = [
  P.employeesRead,
  P.employeesManage,
  P.attendanceManage,
  P.rosterManage,
  P.leaveApprove,
  P.payrollProcess,
  P.payrollApprove,
  P.credentialsManage,
] as const;
export const PAYROLL_VIEWERS = [P.payrollProcess, P.payrollApprove] as const;
export const CREDENTIAL_VIEWERS = [P.credentialsManage, P.employeesRead] as const;
export const ROSTER_VIEWERS = [P.rosterManage, P.attendanceManage] as const;
export const SHIFT_VIEWERS = [P.rosterManage, P.attendanceManage, P.employeesRead] as const;
export const LEAVE_TYPE_VIEWERS = [P.self, P.leaveApprove, P.employeesRead] as const;
export const HOLIDAY_VIEWERS = [P.self, P.attendanceManage, P.leaveApprove] as const;
export const BALANCE_VIEWERS = [P.leaveApprove, P.employeesRead] as const;

export const EMPLOYMENT_TYPES = ['Permanent', 'Contract', 'Consultant', 'Intern', 'Trainee'] as const;
export type EmploymentType = (typeof EMPLOYMENT_TYPES)[number];

export const EMPLOYEE_STATUSES = ['Active', 'Probation', 'OnNotice', 'Suspended', 'Separated'] as const;
export type EmployeeStatus = (typeof EMPLOYEE_STATUSES)[number];
/** Statuses that can be chosen in the form (separation has its own action). */
export const EDITABLE_EMPLOYEE_STATUSES = ['Active', 'Probation', 'OnNotice', 'Suspended'] as const;
export const employeeStatusLabel: Record<EmployeeStatus, string> = {
  Active: 'Active',
  Probation: 'On probation',
  OnNotice: 'Serving notice',
  Suspended: 'Suspended',
  Separated: 'Separated',
};

export const SEPARATION_REASONS = [
  'Resignation',
  'Termination',
  'Retirement',
  'EndOfContract',
  'Death',
  'Absconding',
  'Other',
] as const;
export type SeparationReason = (typeof SEPARATION_REASONS)[number];

export const PAYMENT_MODES = ['BankTransfer', 'Cheque', 'Cash'] as const;
export type SalaryPaymentMode = (typeof PAYMENT_MODES)[number];

export const STAFF_CATEGORIES = ['Medical', 'Nursing', 'Paramedical', 'Administrative', 'Support'] as const;
export type StaffCategory = (typeof STAFF_CATEGORIES)[number];

export const WEEKDAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'] as const;
export type Weekday = (typeof WEEKDAYS)[number];

export const CREDENTIAL_TYPES = ['MedicalCouncilRegistration', 'NursingCouncil', 'BLS', 'ACLS', 'Other'] as const;
export type CredentialType = (typeof CREDENTIAL_TYPES)[number];
export const credentialTypeLabel: Record<CredentialType, string> = {
  MedicalCouncilRegistration: 'Medical council registration',
  NursingCouncil: 'Nursing council registration',
  BLS: 'BLS (basic life support)',
  ACLS: 'ACLS (advanced cardiac life support)',
  Other: 'Other licence or certificate',
};

export type CredentialExpiryStage = 'None' | 'DueIn30Days' | 'DueIn7Days' | 'Expired';

export const ATTENDANCE_STATUSES = ['Present', 'Absent', 'HalfDay', 'Leave', 'Holiday', 'WeekOff', 'OnDuty'] as const;
export type AttendanceStatus = (typeof ATTENDANCE_STATUSES)[number];
export const attendanceStatusLabel: Record<AttendanceStatus, string> = {
  Present: 'Present',
  Absent: 'Absent',
  HalfDay: 'Half day',
  Leave: 'On leave',
  Holiday: 'Holiday',
  WeekOff: 'Week off',
  OnDuty: 'On duty',
};

export const ATTENDANCE_FLAGS = [
  'Late',
  'EarlyExit',
  'MissingPunch',
  'Overtime',
  'WorkedOnOffDay',
  'Unrostered',
  'Regularised',
  'AutoShift',
  'OvertimeWindow',
  'OvertimeUnclosed',
  'OvertimeStartInferred',
] as const;
export type AttendanceFlag = (typeof ATTENDANCE_FLAGS)[number];
export const attendanceFlagLabel: Record<AttendanceFlag, string> = {
  Late: 'Late',
  EarlyExit: 'Left early',
  MissingPunch: 'Missed punch',
  Overtime: 'Overtime',
  WorkedOnOffDay: 'Worked on off day',
  Unrostered: 'No shift planned',
  Regularised: 'Corrected',
  AutoShift: 'Shift from punches',
  OvertimeWindow: 'OT-In/OT-Out recorded',
  OvertimeUnclosed: 'OT-In with no OT-Out: not counted until the return time is corrected',
  OvertimeStartInferred: 'OT start not marked (taken from the punch before the OT-Out)',
};

export const APPROVAL_STATUSES = ['Pending', 'Approved', 'Rejected', 'Cancelled'] as const;
export type ApprovalStatus = (typeof APPROVAL_STATUSES)[number];

/** Where an employee stands now on the live board, in the order the board lists them: those to chase first. */
export const LIVE_STATUSES = [
  'Late',
  'Absent',
  'In',
  'Expected',
  'Left',
  'OnLeave',
  'OnDuty',
  'NoShift',
  'Off',
] as const;
export type LiveStatus = (typeof LIVE_STATUSES)[number];
export const liveStatusLabel: Record<LiveStatus, string> = {
  Late: 'Late, not in',
  Absent: 'Absent',
  In: 'In',
  Expected: 'Expected',
  Left: 'Left',
  OnLeave: 'On leave',
  OnDuty: 'On duty outside',
  NoShift: 'No shift',
  Off: 'Off',
};

/** A day as the roster, weekly off and holidays make it. */
export type DayKind = 'Working' | 'WeekOff' | 'Holiday';

export const REGULARISATION_KINDS = ['MissedPunch', 'OnDuty'] as const;
export type RegularisationKind = (typeof REGULARISATION_KINDS)[number];
export const regularisationKindLabel: Record<RegularisationKind, string> = {
  MissedPunch: 'Missed punch',
  OnDuty: 'On official duty',
};

export const LEAVE_SESSIONS = ['FirstHalf', 'SecondHalf'] as const;
export type LeaveSession = (typeof LEAVE_SESSIONS)[number];

export const HOLIDAY_KINDS = ['National', 'Festival', 'Restricted'] as const;
export type HolidayKind = (typeof HOLIDAY_KINDS)[number];
export const holidayKindLabel: Record<HolidayKind, string> = {
  National: 'National holiday',
  Festival: 'Festival holiday',
  Restricted: 'Restricted (optional, a working day)',
};

export const PAYROLL_RUN_STATUSES = ['Draft', 'Processed', 'Approved', 'Paid', 'Locked'] as const;
export type PayrollRunStatus = (typeof PAYROLL_RUN_STATUSES)[number];

export const PAYROLL_INPUT_KINDS = [
  'Earning',
  'Deduction',
  'LopDaysOverride',
  'TdsOverride',
  'MinimumWageException',
] as const;
export type PayrollInputKind = (typeof PAYROLL_INPUT_KINDS)[number];
export const payrollInputKindLabel: Record<PayrollInputKind, string> = {
  Earning: 'One-off earning',
  Deduction: 'One-off deduction',
  LopDaysOverride: 'Loss-of-pay days (override)',
  TdsOverride: 'TDS for this month (override)',
  MinimumWageException: 'Pay below the minimum wage (exception)',
};

export type PayrollInputSource = 'Manual' | 'Import' | 'Integration';

export const PT_FREQUENCIES = ['Monthly', 'HalfYearly'] as const;
export type ProfessionalTaxFrequency = (typeof PT_FREQUENCIES)[number];

export const SALARY_COMPONENT_KINDS = ['Earning', 'Deduction'] as const;
export type SalaryComponentKind = (typeof SALARY_COMPONENT_KINDS)[number];

export const SALARY_CALCULATION_TYPES = ['Fixed', 'PercentOfBasic'] as const;
export type SalaryCalculationType = (typeof SALARY_CALCULATION_TYPES)[number];

/** How an earning counts in the wages PF is paid on (Code on Social Security 2020, s.2(88)). */
export const WAGE_TREATMENTS = ['Wages', 'Excluded', 'PaidOnLeaving'] as const;
export type WageTreatment = (typeof WAGE_TREATMENTS)[number];
export const wageTreatmentLabel: Record<WageTreatment, string> = {
  Wages: 'Wages (basic, DA, special allowance…)',
  Excluded: 'Left out of wages (house rent, conveyance, overtime…)',
  PaidOnLeaving: 'Paid on leaving (gratuity, retrenchment compensation)',
};
export const wageTreatmentShort: Record<WageTreatment, string> = {
  Wages: 'Wages',
  Excluded: 'Above half only',
  PaidOnLeaving: 'No',
};

export type PunchDirection = 'Unknown' | 'In' | 'Out';
export type PunchSource = 'Adms' | 'DeviceApi' | 'Regularisation' | 'Pull';

export type RosterConflictKind =
  | 'NotEmployed'
  | 'DuplicateAssignment'
  | 'WeekOffWithShift'
  | 'OverlappingShifts'
  | 'InsufficientRest'
  | 'OnLeave'
  | 'RegistrationLapsed'
  | 'ExcessDailyHours'
  | 'ExcessWeeklyHours'
  | 'ConsecutiveNights';
/** `Override`: saved only with the planner's reason (a shift on a day the employee's council registration has lapsed). */
export type ConflictSeverity = 'Warning' | 'Error' | 'Override';

/** A roster period's life (ROS-01): planned, then live for staff (each change a revision), then final for attendance and pay. */
export const ROSTER_PERIOD_STATUSES = ['Draft', 'Published', 'Locked'] as const;
export type RosterPeriodStatus = (typeof ROSTER_PERIOD_STATUSES)[number];
export const ROSTER_PERIOD_STATUS_LABEL: Record<RosterPeriodStatus, string> = {
  Draft: 'Draft',
  Published: 'Published',
  Locked: 'Locked',
};

export type RosterRevisionKind = 'Published' | 'Changed' | 'Swap' | 'Locked';
export const ROSTER_REVISION_LABEL: Record<RosterRevisionKind, string> = {
  Published: 'Published',
  Changed: 'Changed',
  Swap: 'Swap approved',
  Locked: 'Locked',
};

/** A roster rule's weight (ROS-03): `Warn` goes ahead once acknowledged, `Block` must be fixed before publishing. */
export const RULE_SEVERITIES = ['Warn', 'Block'] as const;
export type RuleSeverity = (typeof RULE_SEVERITIES)[number];

export type RosterSwapKind = 'Swap' | 'Change';
export const ROSTER_SWAP_STATUSES = [
  'AwaitingColleague',
  'Declined',
  'AwaitingApproval',
  'Approved',
  'Rejected',
  'Cancelled',
  'Lapsed',
] as const;
export type RosterSwapStatus = (typeof ROSTER_SWAP_STATUSES)[number];
export const ROSTER_SWAP_STATUS_LABEL: Record<RosterSwapStatus, string> = {
  AwaitingColleague: 'Waiting for the colleague',
  Declined: 'Declined by the colleague',
  AwaitingApproval: 'Waiting for HR',
  Approved: 'Approved',
  Rejected: 'Rejected by HR',
  Cancelled: 'Cancelled',
  Lapsed: 'Lapsed',
};

/** The step of a rotation pattern that means a week off (RotationPattern.OffCode). */
export const ROTATION_OFF = 'OFF';

export const TITLES = ['Dr.', 'Mr.', 'Ms.', 'Mrs.'] as const;

/** Plain words and colour for a credential's expiry stage ("Expires in 5 days"). */
export function credentialExpiry(
  stage: CredentialExpiryStage,
  daysToExpiry: number | null,
): { label: string; tone: 'danger' | 'warning' | 'success' | 'informative' } {
  if (stage === 'Expired' || (daysToExpiry !== null && daysToExpiry < 0)) {
    return {
      label:
        daysToExpiry !== null && daysToExpiry < 0
          ? `Expired ${-daysToExpiry} day${daysToExpiry === -1 ? '' : 's'} ago`
          : 'Expired',
      tone: 'danger',
    };
  }
  if (daysToExpiry === null) {
    return { label: 'No expiry', tone: 'informative' };
  }
  const label = daysToExpiry === 0 ? 'Expires today' : `Expires in ${daysToExpiry} day${daysToExpiry === 1 ? '' : 's'}`;
  if (stage === 'DueIn7Days' || daysToExpiry <= 7) {
    return { label, tone: 'danger' };
  }
  if (stage === 'DueIn30Days' || daysToExpiry <= 30) {
    return { label, tone: 'warning' };
  }
  return { label: 'Valid', tone: 'success' };
}

// ------------------------------------------------------------------ overtime

/** Who can decide an overtime request: Operations first, then HR (the full list and raising on behalf is attendance management). */
export const OVERTIME_VIEWERS = [P.overtimeOperations, P.overtimeApprove, P.attendanceManage] as const;

export const OVERTIME_CATEGORIES = [
  'Procedure',
  'Emergency',
  'Camp',
  'PatientTransfer',
  'StaffCover',
  'ShiftHandover',
  'FestivalDuty',
  'Other',
] as const;
export type OvertimeCategory = (typeof OVERTIME_CATEGORIES)[number];
export const overtimeCategoryLabel: Record<OvertimeCategory, string> = {
  Procedure: 'Procedure',
  Emergency: 'Emergency',
  Camp: 'Camp',
  PatientTransfer: 'Patient transfer',
  StaffCover: 'Staff cover',
  ShiftHandover: 'Shift handover',
  FestivalDuty: 'Festival duty',
  Other: 'Other',
};

export const OVERTIME_LOCATIONS = ['OnPremises', 'OffPremises'] as const;
export type OvertimeLocation = (typeof OVERTIME_LOCATIONS)[number];
export const overtimeLocationLabel: Record<OvertimeLocation, string> = {
  OnPremises: 'On the premises',
  OffPremises: 'Away from the hospital',
};

export const OVERTIME_STATUSES = ['PendingOperations', 'PendingHr', 'Approved', 'Rejected', 'Cancelled'] as const;
export type OvertimeStatus = (typeof OVERTIME_STATUSES)[number];
export const overtimeStatusLabel: Record<OvertimeStatus, string> = {
  PendingOperations: 'Waiting for Operations',
  PendingHr: 'Waiting for HR',
  Approved: 'Approved',
  Rejected: 'Rejected',
  Cancelled: 'Cancelled',
};

export type OvertimeStage = 'Operations' | 'Hr';
export const overtimeStageLabel: Record<OvertimeStage, string> = { Operations: 'Operations', Hr: 'HR' };

export const OVERTIME_EXCEPTIONS = ['Unapproved', 'NoEvidence', 'ShortOfApproved', 'Pending', 'Unclosed'] as const;
export type OvertimeExceptionKind = (typeof OVERTIME_EXCEPTIONS)[number];
export const overtimeExceptionLabel: Record<OvertimeExceptionKind, string> = {
  Unapproved: 'Unapproved',
  NoEvidence: 'No evidence',
  ShortOfApproved: 'Short of approved',
  Pending: 'Pending',
  Unclosed: 'OT-In not closed',
};
export const overtimeExceptionHint: Record<OvertimeExceptionKind, string> = {
  Unapproved: 'The reader shows overtime that nobody applied for: it will not be paid.',
  NoEvidence:
    "Overtime was approved but the reader shows none: nothing is paid unless the day's attendance is corrected.",
  ShortOfApproved: 'More was approved than the reader shows: only what the reader shows is paid.',
  Pending: 'A request for the day is still waiting for an approval.',
  Unclosed:
    'An OT-In nothing closed: its minutes are not counted until the return time is corrected by a missed-punch correction.',
};
