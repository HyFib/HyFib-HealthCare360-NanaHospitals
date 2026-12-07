import type { Address, Gender, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type {
  ApprovalStatus,
  AttendanceStatus,
  ConflictSeverity,
  CredentialExpiryStage,
  CredentialType,
  DayKind,
  EmployeeStatus,
  EmploymentType,
  HolidayKind,
  LeaveSession,
  LiveStatus,
  OvertimeCategory,
  OvertimeExceptionKind,
  OvertimeLocation,
  OvertimeStage,
  OvertimeStatus,
  PayrollInputKind,
  PayrollInputSource,
  PayrollRunStatus,
  ProfessionalTaxFrequency,
  PunchDirection,
  PunchSource,
  RegularisationKind,
  RosterConflictKind,
  RosterPeriodStatus,
  RosterRevisionKind,
  RosterSwapKind,
  RosterSwapStatus,
  RuleSeverity,
  SalaryCalculationType,
  SalaryComponentKind,
  SalaryPaymentMode,
  SeparationReason,
  StaffCategory,
  WageTreatment,
  Weekday,
} from './labels';

// ------------------------------------------------------------------ employees and masters

export interface EmployeeListItem {
  id: string;
  employeeCode: string;
  fullName: string;
  gender: Gender;
  departmentId: string | null;
  departmentName: string | null;
  designationId: string | null;
  designationName: string | null;
  employmentType: EmploymentType;
  status: EmployeeStatus;
  joiningDate: string;
  phoneMasked: string | null;
  hasUserAccount: boolean;
  biometricPin: string | null;
}

export interface EmployeeDetail {
  id: string;
  employeeCode: string;
  title: string | null;
  firstName: string;
  middleName: string | null;
  lastName: string | null;
  fullName: string;
  gender: Gender;
  dateOfBirth: string | null;
  phone: string | null;
  email: string | null;
  address: Address;
  emergencyContactName: string | null;
  emergencyContactPhone: string | null;
  departmentId: string | null;
  departmentName: string | null;
  designationId: string | null;
  designationName: string | null;
  employmentType: EmploymentType;
  status: EmployeeStatus;
  joiningDate: string;
  confirmationDate: string | null;
  leavingDate: string | null;
  separationReason: SeparationReason | null;
  separationNote: string | null;
  reportingManagerId: string | null;
  reportingManagerName: string | null;
  userId: string | null;
  practitionerId: string | null;
  biometricPin: string | null;
  defaultShiftId: string | null;
  /**
   * The other shifts the employee works (a nurse on mornings, evenings and nights): a day without a roster entry is planned on
   * the one read from its punches, among these and the usual shift (auto shift). Empty: the usual shift alone.
   */
  autoShiftIds?: string[] | null;
  weeklyOff: Weekday | null;
  isAttendanceExempt: boolean;
  hasDisability: boolean;
  disabilityCertificateNumber: string | null;
  disabilityIssuedBy: string | null;
  /** The last day the certificate is valid; the ₹25,000 ESI ceiling stops after it. null: a permanent certificate. */
  disabilityValidUntil: string | null;
  /** The scanned certificate in the encrypted file store. */
  disabilityCertificateFileId: string | null;
  paymentMode: SalaryPaymentMode;
  bankName: string | null;
  bankAccountMasked: string | null;
  bankIfscMasked: string | null;
  panMasked: string | null;
  uan: string | null;
  pfNumber: string | null;
  esiNumber: string | null;
  photoFileId: string | null;
  notes: string | null;
  version: number;
  /** Salary payment details asked for and waiting for a second person (maker-checker slice 11); the ones above stay in force until then. */
  pendingPaymentDetails?: PendingPaymentDetails | null;
}

export interface PendingPaymentDetails {
  approvalId: string;
  paymentMode: SalaryPaymentMode;
  bankName: string | null;
  bankAccountMasked: string | null;
  bankIfscMasked: string | null;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

export interface BankDetailsInput {
  bankName: string | null;
  accountNumber: string;
  ifsc: string;
}

export interface SaveEmployeeRequest {
  title: string | null;
  firstName: string;
  middleName: string | null;
  lastName: string | null;
  gender: Gender;
  dateOfBirth: string | null;
  phone: string | null;
  email: string | null;
  address: Address | null;
  emergencyContactName: string | null;
  emergencyContactPhone: string | null;
  departmentId: string | null;
  designationId: string | null;
  employmentType: EmploymentType;
  status: EmployeeStatus;
  joiningDate: string;
  confirmationDate: string | null;
  reportingManagerId: string | null;
  userId: string | null;
  practitionerId: string | null;
  biometricPin: string | null;
  defaultShiftId: string | null;
  /** The other shifts the employee works, read from the punches on days without a roster entry (auto shift). */
  autoShiftIds: string[];
  weeklyOff: Weekday | null;
  isAttendanceExempt: boolean;
  /** Raises the ESI wage ceiling to the one for a person with a disability; needs the certificate number. */
  hasDisability: boolean;
  disabilityCertificateNumber: string | null;
  disabilityIssuedBy: string | null;
  disabilityValidUntil: string | null;
  disabilityCertificateFileId: string | null;
  paymentMode: SalaryPaymentMode;
  /** null keeps the stored PAN, "" removes it. */
  pan: string | null;
  uan: string | null;
  pfNumber: string | null;
  esiNumber: string | null;
  photoFileId: string | null;
  notes: string | null;
  bank: BankDetailsInput | null;
  version: number | null;
}

/**
 * Salary payment details as they should be, asked for a second person's approval. No account number keeps the account on
 * record (switching to cash, or back to it).
 */
export interface UpdateBankDetailsRequest {
  paymentMode: SalaryPaymentMode;
  bankName: string | null;
  accountNumber: string | null;
  ifsc: string | null;
  confirmSharedAccount: boolean;
  reason: string;
  version: number;
}

export interface SeparateEmployeeRequest {
  lastWorkingDay: string;
  reason: SeparationReason;
  note: string | null;
  version: number;
}

/** A separation made, and what a payroll already approved paid for days after the last working day, to recover in the settlement. */
export interface SeparationOutcome {
  warnings: string[];
}

/** Attendance computed: the employee-days written, and the months left as they were because their payroll is approved. */
export interface ComputeAttendanceResult {
  employeeDays: number;
  skippedMonths: string[];
}

export interface EmployeeCreated {
  id: string;
  employeeCode: string;
  /** The request a new employee's bank account waits in, when one was given. */
  bankApprovalId?: string | null;
}

/** A change to pay waiting for a second person: a salary structure, an earning or override, an import, a deduction taken off. */
export interface PendingPayChange {
  approvalId: string;
  kind: string;
  employeeId: string | null;
  inputId: string | null;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

/** A leave credit waiting for a second person. */
export interface PendingLeaveAdjustment {
  approvalId: string;
  leaveTypeId: string;
  year: number;
  days: number;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

export type LeaveEncashmentKind = 'InService' | 'Separation';

/** Leave paid out: in service through payroll, or on leaving in the full and final settlement. */
export interface LeaveEncashmentDto {
  id: string;
  leaveTypeId: string;
  leaveTypeCode: string;
  year: number;
  kind: LeaveEncashmentKind;
  days: number;
  dailyRate: number;
  amount: number;
  payrollRunId: string | null;
  payrollMonth: string | null;
  lastWorkingDay: string | null;
  reason: string;
  createdAt: string;
}

/** An in-service encashment waiting for someone else who approves payroll. */
export interface PendingLeaveEncashment {
  approvalId: string;
  leaveTypeId: string;
  year: number;
  days: number;
  amount: number;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

/** What may be encashed now of a leave type that pays out in service. */
export interface EncashableLeaveDto {
  leaveTypeId: string;
  leaveTypeCode: string;
  leaveTypeName: string;
  year: number;
  capPerYear: number;
  minimumBalance: number;
  encashedThisYear: number;
  waiting: number;
  mostDays: number;
  dailyRate: number;
}

export interface EncashLeaveRequest {
  employeeId: string;
  leaveTypeId: string;
  year: number;
  days: number;
  payYear: number;
  payMonth: number;
  reason: string;
}

/** A write that may answer 202 with the request it waits in: tells the two answers apart. */
export function isApprovalRequest(value: unknown): value is ApprovalRequestDto {
  return typeof value === 'object' && value !== null && 'kind' in value && 'status' in value;
}

export interface DesignationDto {
  id: string;
  code: string;
  name: string;
  category: StaffCategory;
  grade: number;
  isActive: boolean;
  version: number;
}

export interface SaveDesignationRequest {
  code: string;
  name: string;
  category: StaffCategory;
  grade: number;
  isActive: boolean;
  version: number | null;
}

export interface CredentialDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  type: CredentialType;
  name: string;
  number: string;
  issuingAuthority: string | null;
  issuedOn: string | null;
  expiresOn: string | null;
  stage: CredentialExpiryStage;
  daysToExpiry: number | null;
  fileId: string | null;
  notes: string | null;
  version: number;
}

export interface SaveCredentialRequest {
  type: CredentialType;
  name: string;
  number: string;
  issuingAuthority: string | null;
  issuedOn: string | null;
  expiresOn: string | null;
  fileId: string | null;
  notes: string | null;
  version: number | null;
}

// ------------------------------------------------------------------ shifts and roster

export interface ShiftDto {
  id: string;
  code: string;
  name: string;
  startTime: string;
  endTime: string;
  breakMinutes: number;
  graceMinutes: number;
  isNightShift: boolean;
  halfDayMinutes: number;
  fullDayMinutes: number;
  overtimeThresholdMinutes: number;
  durationMinutes: number;
  color: string | null;
  isActive: boolean;
  version: number;
  /** A doctor on this duty sees outpatients: their OPD slots on a rostered day are within it (ROS-07). */
  allowsOpd: boolean;
}

export interface SaveShiftRequest {
  code: string;
  name: string;
  startTime: string;
  endTime: string;
  breakMinutes: number;
  graceMinutes: number;
  isNightShift: boolean;
  halfDayMinutes: number | null;
  fullDayMinutes: number | null;
  overtimeThresholdMinutes: number;
  color: string | null;
  isActive: boolean;
  version: number | null;
  allowsOpd: boolean;
}

export interface RosterEntryDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  date: string;
  shiftId: string | null;
  shiftCode: string | null;
  shiftName: string | null;
  color: string | null;
  startTime: string | null;
  endTime: string | null;
  isWeekOff: boolean;
  notes: string | null;
  version: number;
  /** The roster period the cell belongs to (null for a cell planned before periods). */
  periodId?: string | null;
}

export interface RosterAssignmentInput {
  employeeId: string;
  date: string;
  shiftId: string | null;
  isWeekOff: boolean;
  notes: string | null;
}

/** A roster entry as the planner saw it, with its version (REL-04). */
export interface RosterEntryVersion {
  id: string;
  version: number;
}

export interface SaveRosterRequest {
  assignments: RosterAssignmentInput[];
  replaceExisting: boolean;
  acknowledgeWarnings: boolean;
  /** The entries the grid showed in the cells it changes: one changed or added there since is not overwritten. */
  replacing?: RosterEntryVersion[];
  /**
   * The planner's reason (at least 10 characters) for putting someone on a shift on a day their medical or nursing
   * council registration has lapsed; without it such a save is refused (`roster.registration_lapsed`). Audited.
   */
  overrideReason?: string | null;
  /**
   * Why a published roster changes (at least 10 characters): each change to a published period is a revision with its
   * reason, and without one it is refused (`roster.reason_required`). It also acknowledges the change's warnings.
   */
  changeReason?: string | null;
  /** Cells to take away, with the versions the planner saw. */
  remove?: RosterEntryVersion[];
}

export interface CopyRosterWeekRequest {
  sourceWeekStart: string;
  targetWeekStart: string;
  departmentId: string | null;
  acknowledgeWarnings: boolean;
  /** As for a save: the reason for rostering someone whose council registration has lapsed. */
  overrideReason?: string | null;
  changeReason?: string | null;
}

export interface RosterConflictDto {
  employeeId: string;
  employeeName: string | null;
  date: string;
  kind: RosterConflictKind;
  severity: ConflictSeverity;
  message: string;
}

export interface RosterCheckResult {
  canSave: boolean;
  hasWarnings: boolean;
  conflicts: RosterConflictDto[];
  /** Someone's council registration has lapsed on a day they are put on a shift: the save needs the planner's reason. */
  needsOverrideReason: boolean;
}

export interface RosterSaveResult {
  saved: number;
  replaced: number;
  warnings: RosterConflictDto[];
}

// ------------------------------------------------------------------ roster periods, rules, coverage, rotations, swaps

/** One person's row of the roster board, with their cells in the range (ROS-08). */
export interface RosterBoardRowDto {
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  departmentId: string | null;
  departmentName: string | null;
  designationName: string | null;
  category: StaffCategory | null;
  /** Linked to a practitioner: a published roster of theirs decides their OPD slots. */
  isDoctor: boolean;
  entries: RosterEntryDto[];
}

export interface RosterBoardFilters {
  from: string;
  to: string;
  departmentId?: string;
  category?: StaffCategory;
  search?: string;
  page?: number;
}

export interface RosterPeriodDto {
  id: string;
  /** Null: the whole facility. */
  departmentId: string | null;
  departmentName: string | null;
  fromDate: string;
  toDate: string;
  name: string;
  status: RosterPeriodStatus;
  publishedAt: string | null;
  lockedAt: string | null;
  revisionCount: number;
  entries: number;
  version: number;
}

export interface CreateRosterPeriodRequest {
  departmentId: string | null;
  fromDate: string;
  toDate: string;
  name: string | null;
}

export interface RosterRevisionChangeDto {
  employeeId: string;
  employeeName: string;
  date: string;
  before: string | null;
  after: string | null;
}

export interface RosterRevisionDto {
  id: string;
  number: number;
  kind: RosterRevisionKind;
  reason: string;
  changedByName: string;
  changedAt: string;
  /** The warnings or coverage gaps the change went ahead with. */
  acknowledged: string | null;
  changes: RosterRevisionChangeDto[];
}

export interface CoverageDayDto {
  date: string;
  departmentId: string;
  departmentName: string | null;
  shiftId: string;
  shiftCode: string;
  category: StaffCategory;
  required: number;
  rostered: number;
  isShort: boolean;
}

/** Whether a period can be published now (ROS-03, ROS-04): every Block fixed; warnings and gaps need a reason. */
export interface RosterPeriodReview {
  canPublish: boolean;
  needsReason: boolean;
  conflicts: RosterConflictDto[];
  gaps: CoverageDayDto[];
}

export interface CoverageMinimumDto {
  id: string;
  departmentId: string;
  departmentName: string | null;
  shiftId: string;
  shiftCode: string | null;
  category: StaffCategory;
  minimum: number;
  version: number;
}

/** The roster rules of one scope: `default` (everyone at the facility), or a staff category (`Nursing`); unset ones show what applies. */
export interface RosterRulesDto {
  scope: string;
  category: StaffCategory | null;
  isSet: boolean;
  minimumRestHours: number;
  restSeverity: RuleSeverity;
  maxHoursPerDay: number | null;
  dailySeverity: RuleSeverity;
  maxHoursPerWeek: number | null;
  weeklySeverity: RuleSeverity;
  maxConsecutiveNights: number | null;
  nightsSeverity: RuleSeverity;
  leaveSeverity: RuleSeverity;
  registrationSeverity: RuleSeverity;
  version: number | null;
}

export type SaveRosterRulesRequest = Omit<RosterRulesDto, 'scope' | 'category' | 'isSet'>;

export interface RotationPatternDto {
  id: string;
  name: string;
  /** Shift codes, OFF for a week off, repeated in order. */
  steps: string[];
  isActive: boolean;
  version: number;
}

export interface SaveRotationPatternRequest {
  name: string;
  steps: string[];
  isActive: boolean;
  version: number | null;
}

export interface ApplyRotationRequest {
  patternId: string;
  members: { employeeId: string; startStep: number }[];
  from: string | null;
  to: string | null;
  overwrite: boolean;
}

/** A swap or change one employee asked for (ROS-06): the colleague agrees to a swap, then HR approves. */
export interface RosterSwapDto {
  id: string;
  kind: RosterSwapKind;
  status: RosterSwapStatus;
  requesterId: string;
  requesterName: string;
  requesterDate: string;
  requesterDuty: string;
  colleagueId: string | null;
  colleagueName: string | null;
  colleagueDate: string | null;
  colleagueDuty: string | null;
  requestedDuty: string | null;
  reason: string;
  responseNote: string | null;
  requestedAt: string;
  approvalId: string | null;
  approvalVersion: number | null;
  version: number;
}

export interface CreateRosterSwapRequest {
  kind: RosterSwapKind;
  entryId: string;
  colleagueEntryId: string | null;
  shiftId: string | null;
  weekOff: boolean;
  reason: string;
}

/** A published duty of a colleague in one's department, to ask to swap with. */
export interface ColleagueDutyDto {
  entryId: string;
  employeeId: string;
  employeeName: string;
  date: string;
  duty: string;
}

// ------------------------------------------------------------------ biometric attendance

export interface BiometricDeviceDto {
  id: string;
  serialNumber: string;
  name: string;
  location: string | null;
  departmentId: string | null;
  model: string | null;
  allowedIpAddress: string | null;
  hasApiKey: boolean;
  isActive: boolean;
  lastPushAt: string | null;
  lastHandshakeAt: string | null;
  lastIpAddress: string | null;
  isOnline: boolean;
  version: number;
  connection: BiometricConnection;
  /** A terminal HC360 reads: its IP address, port and how often it is read. */
  pullAddress: string | null;
  pullPort: number;
  pullEveryMinutes: number;
  lastPullAt: string | null;
  /** Why the last read failed; null when it worked. */
  lastPullError: string | null;
  /** How far the terminal's clock was ahead (positive) or behind when last read. */
  clockOffsetSeconds: number | null;
  /** When HR was told the terminal had gone quiet. */
  offlineSince: string | null;
  /** What a terminal HC360 reads says about itself when read; null until it has said (or it cannot say). */
  firmware: string | null;
  reportedModel: string | null;
  /** People enrolled, fingerprints and faces stored, and punches held, each with the terminal's room for them. */
  userCount: number | null;
  userCapacity: number | null;
  fingerprintCount: number | null;
  fingerprintCapacity: number | null;
  faceCount: number | null;
  faceCapacity: number | null;
  recordCount: number | null;
  recordCapacity: number | null;
  /** When the terminal last said what it holds. */
  infoReadAt: string | null;
}

/** Push: the terminal sends its punches (ADMS or the punch API). Pull: HC360 reads it. */
export type BiometricConnection = 'Push' | 'Pull';

export interface SaveBiometricDeviceRequest {
  serialNumber: string;
  name: string;
  location: string | null;
  departmentId: string | null;
  model: string | null;
  allowedIpAddress: string | null;
  isActive: boolean;
  version: number | null;
  connection: BiometricConnection;
  pullAddress: string | null;
  pullPort: number | null;
  pullEveryMinutes: number | null;
}

/** The key is shown once; a terminal HC360 reads gets none (null). */
export interface DeviceKeyIssued {
  deviceId: string;
  serialNumber: string;
  apiKey: string | null;
}

/** How this facility's terminals are read: `zkteco`, `simulator`, or null with the reason. */
export interface AttendanceTerminalReading {
  provider: string | null;
  problem: string | null;
}

export interface PunchIngestResult {
  accepted: number;
  duplicates: number;
  unknownPins: number;
  rejected: number;
}

/** What reading a terminal brought in. */
export interface TerminalPullResult {
  success: boolean;
  error: string | null;
  read: number;
  earlier: number;
  punches: PunchIngestResult | null;
  clockOffsetSeconds: number | null;
}

export interface TerminalClockResult {
  success: boolean;
  error: string | null;
}

/** A person enrolled on a terminal, with the employee whose terminal PIN it is (none when no employee has it). */
export interface TerminalUserDto {
  pin: string;
  /** The name typed on the terminal, if any. */
  name: string | null;
  /** Enrols people or manages the terminal. */
  isAdministrator: boolean;
  /** Switched off on the terminal: their punches are refused there. */
  isDisabled: boolean;
  employeeId: string | null;
  employeeCode: string | null;
  employeeName: string | null;
  employeeStatus: EmployeeStatus | null;
  /** The employee's last working day, once they have left: they should be removed from the terminal. */
  leavingDate: string | null;
  /** Punches with this PIN that belong to no employee yet; linked when the PIN is assigned. */
  unmatchedPunches: number;
}

/** Someone expected to punch on a terminal who is not enrolled on it; `pin` is their terminal PIN, if they have one. */
export interface NotEnrolledEmployeeDto {
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  pin: string | null;
}

/** The people enrolled on a terminal, read from it when asked, and the staff who cannot punch there. */
export interface TerminalUsersResult {
  success: boolean;
  error: string | null;
  readAt: string;
  users: TerminalUserDto[];
  notEnrolled: NotEnrolledEmployeeDto[];
}

export interface PunchDto {
  id: string;
  employeeId: string | null;
  employeeName: string | null;
  pin: string;
  punchedAt: string;
  direction: PunchDirection;
  verifyMode: number | null;
  source: PunchSource;
  deviceName: string | null;
}

export interface UnmatchedPinDto {
  pin: string;
  punchCount: number;
  firstPunchAt: string;
  lastPunchAt: string;
}

export interface AttendanceDayDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  date: string;
  status: AttendanceStatus;
  shiftCode: string | null;
  firstIn: string | null;
  lastOut: string | null;
  workedMinutes: number;
  lateMinutes: number;
  earlyExitMinutes: number;
  overtimeMinutes: number;
  /** Minutes inside closed OT-In/OT-Out windows, approved or not (not overtime when inside the duty). */
  overtimeWindowMinutes: number;
  /**
   * Minutes short of the schedule. null = the day was worked out before short hours were recorded: not known, which is not
   * the same as none (computing the day again fills it in).
   */
  shortfallMinutes: number | null;
  presentDays: number;
  paidLeaveDays: number;
  unpaidLeaveDays: number;
  absentDays: number;
  offDays: number;
  /** Flags enum as sent by the server: "None" or "Late, MissingPunch". */
  flags: string;
  punchCount: number;
  isLocked: boolean;
}

/** One employee on the live attendance board, from today's punches so far. */
export interface AttendanceBoardRow {
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  departmentId: string | null;
  departmentName: string | null;
  designationName: string | null;
  status: LiveStatus;
  /** The shift day shown: yesterday's while a night shift that began then is still running. */
  date: string;
  dayKind: DayKind;
  shiftCode: string | null;
  shiftName: string | null;
  shiftStart: string | null;
  shiftEnd: string | null;
  /** The shift was read from the punches (auto shift), not rostered. */
  isShiftDetected: boolean;
  firstIn: string | null;
  lastPunch: string | null;
  /** The terminal of the latest punch; null when it is a corrected time. */
  lastTerminal: string | null;
  /** Punches of the day so far, a punch pressed twice counted once. */
  punchCount: number;
  /** How late the arrival was; while late and not in, how long since the shift began. */
  lateMinutes: number;
  earlyExitMinutes: number;
  leaveDays: number;
}

export interface BoardTerminalDto {
  id: string;
  name: string;
  location: string | null;
  connection: BiometricConnection;
  lastHeardAt: string | null;
  isOnline: boolean;
}

export interface AttendanceBoardDto {
  asOf: string;
  /** Today, in the hospital's time zone. */
  date: string;
  rows: AttendanceBoardRow[];
  terminals: BoardTerminalDto[];
}

export interface AttendanceSummaryRow {
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  departmentName: string | null;
  recordedDays: number;
  presentDays: number;
  paidLeaveDays: number;
  unpaidLeaveDays: number;
  absentDays: number;
  offDays: number;
  lateDays: number;
  lateMinutes: number;
  overtimeMinutes: number;
  /** The month's minutes inside closed OT-In/OT-Out windows. */
  overtimeWindowMinutes: number;
  /** The month's minutes short of the schedule, on the days where they are known. */
  shortfallMinutes: number;
  /** Days worked out before short hours were recorded: their shortfall is not in `shortfallMinutes`. */
  shortfallUnknownDays: number;
  missingPunchDays: number;
  /** Days worked on a night shift: the night-duty allowance. */
  nightShifts: number;
  /** Days worked on each shift, most first. */
  shifts: ShiftDaysDto[];
}

/** Days worked on one shift, by its code. */
export interface ShiftDaysDto {
  code: string;
  days: number;
}

export interface RegularisationDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  date: string;
  kind: RegularisationKind;
  requestedIn: string | null;
  requestedOut: string | null;
  reason: string;
  status: ApprovalStatus;
  createdAt: string;
  decidedAt: string | null;
  decisionNote: string | null;
}

export interface RequestRegularisationRequest {
  date: string;
  kind: RegularisationKind;
  requestedIn: string | null;
  requestedOut: string | null;
  reason: string;
}

// ------------------------------------------------------------------ overtime

/** What the attendance reader proves for the day of an overtime request. Nothing is proved until the day is computed. */
export interface OvertimeEvidenceDto {
  computed: boolean;
  workedMinutes: number;
  /** The overtime the day's attendance proves. */
  overtimeMinutes: number;
  /** Minutes inside closed OT-In/OT-Out windows (sent once the attendance slice is in; absent before). */
  overtimeWindowMinutes?: number;
  /** Flags enum as sent by the server: "None" or "Overtime, OvertimeWindow". */
  flags: string;
  /**
   * The attendance day all this is read from, when it is not the day the request starts: the night shift's day, for
   * overtime the morning after it. Absent when it is the request's own day.
   */
  date?: string | null;
}

export interface OvertimeRequestDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  departmentName: string | null;
  workDate: string;
  /** "HH:mm:ss"; an end earlier than the start is the next morning's. */
  startTime: string;
  endTime: string;
  /** The minutes asked for, worked out when it was raised. */
  minutes: number;
  category: OvertimeCategory;
  location: OvertimeLocation;
  place: string | null;
  reason: string;
  status: OvertimeStatus;
  requestedByName: string;
  requestedAt: string;
  raisedOnBehalf: boolean;
  operationsApproverName: string | null;
  operationsDecidedAt: string | null;
  operationsNote: string | null;
  hrApproverName: string | null;
  hrDecidedAt: string | null;
  hrNote: string | null;
  rejectedAtStage: OvertimeStage | null;
  rejectionReason: string | null;
  cancelledAt: string | null;
  evidence: OvertimeEvidenceDto;
  /**
   * What paid it (sent once payroll pays overtime; absent before): the payroll, or, with no payroll, the employee's full and final
   * settlement, whose month is that of the last working day.
   */
  paidIn?: { payrollRunId: string | null; year: number; month: number } | null;
  version: number;
}

/** The fields of an application, as the employee sends them (and HR on their behalf, with the employee). */
export interface RaiseOvertimeRequest {
  workDate: string;
  startTime: string;
  endTime: string;
  category: OvertimeCategory;
  location: OvertimeLocation;
  place: string | null;
  reason: string;
}

export interface RaiseOvertimeOnBehalfRequest extends RaiseOvertimeRequest {
  employeeId: string;
}

export interface OvertimeFilters {
  status?: OvertimeStatus;
  from?: string;
  to?: string;
  employeeId?: string;
  departmentId?: string;
  page?: number;
  pageSize?: number;
}

export interface OvertimeTermsDto {
  standardMonthlyHours: number;
  rateMultiplier: number;
  blockMinutes: number;
  applyWithinDays: number;
  standardDayMinutes: number;
}

export interface OvertimePolicyDto {
  id: string;
  effectiveFrom: string;
  standardMonthlyHours: number;
  rateMultiplier: number;
  blockMinutes: number;
  applyWithinDays: number;
  notes: string | null;
  createdAt: string;
  version: number;
}

export interface OvertimePoliciesDto {
  default: OvertimeTermsDto;
  inForce: OvertimeTermsDto;
  today: string;
  versions: OvertimePolicyDto[];
}

export interface AddOvertimePolicyRequest {
  effectiveFrom: string;
  standardMonthlyHours: number;
  rateMultiplier: number;
  blockMinutes: number;
  applyWithinDays: number;
  notes: string | null;
}

export interface OvertimeReconciliationDayDto {
  date: string;
  computed: boolean;
  evidencedMinutes: number;
  approvedMinutes: number;
  pendingMinutes: number;
  payableMinutes: number;
  exceptions: OvertimeExceptionKind[];
  /** Flags enum as sent by the server, as on attendance days. */
  flags: string;
}

export interface OvertimeReconciliationTotalsDto {
  days: number;
  evidencedMinutes: number;
  approvedMinutes: number;
  pendingMinutes: number;
  payableMinutes: number;
  exceptionDays: number;
}

export interface OvertimeReconciliationEmployeeDto {
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  totals: OvertimeReconciliationTotalsDto;
  days: OvertimeReconciliationDayDto[];
}

export interface OvertimeReconciliationDto {
  year: number;
  month: number;
  employees: OvertimeReconciliationEmployeeDto[];
  totals: OvertimeReconciliationTotalsDto;
}

// ------------------------------------------------------------------ leave

export interface LeaveTypeDto {
  id: string;
  code: string;
  name: string;
  annualQuota: number;
  carryForwardCap: number;
  isEncashable: boolean;
  isPaid: boolean;
  allowHalfDay: boolean;
  tracksBalance: boolean;
  countsNonWorkingDays: boolean;
  maxDaysPerRequest: number | null;
  documentRequiredAfterDays: number | null;
  applicableGender: Gender | null;
  isActive: boolean;
  version: number;
  /** Most days encashed a year while in service; null when the type pays out only on leaving. */
  inServiceEncashmentDaysPerYear: number | null;
  /** Days kept in the balance after an in-service encashment. */
  minimumBalanceAfterEncashment: number;
}

export type SaveLeaveTypeRequest = Omit<LeaveTypeDto, 'id' | 'version'> & { version: number | null };

export interface HolidayDto {
  id: string;
  date: string;
  name: string;
  kind: HolidayKind;
}

export interface LeaveBalanceDto {
  id: string | null;
  leaveTypeId: string;
  leaveTypeCode: string;
  leaveTypeName: string;
  year: number;
  opening: number;
  credited: number;
  adjusted: number;
  availed: number;
  encashed: number;
  closing: number;
  pending: number;
  available: number;
}

export interface CreditLeaveResult {
  employees: number;
  balancesCreated: number;
}

export interface AdjustLeaveBalanceRequest {
  employeeId: string;
  leaveTypeId: string;
  year: number;
  days: number;
  reason: string;
}

export interface ApplyLeaveRequest {
  leaveTypeId: string;
  fromDate: string;
  fromSession: LeaveSession;
  toDate: string;
  toSession: LeaveSession;
  reason: string;
  attachmentFileId: string | null;
}

export interface LeaveRequestDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  leaveTypeId: string;
  leaveTypeCode: string;
  fromDate: string;
  fromSession: LeaveSession;
  toDate: string;
  toSession: LeaveSession;
  days: number;
  reason: string;
  status: ApprovalStatus;
  appliedAt: string;
  decidedAt: string | null;
  decisionNote: string | null;
  attachmentFileId: string | null;
}

// ------------------------------------------------------------------ payroll

export interface SalaryComponentDto {
  id: string;
  code: string;
  name: string;
  kind: SalaryComponentKind;
  calculationType: SalaryCalculationType;
  defaultValue: number;
  isTaxable: boolean;
  wageTreatment: WageTreatment;
  isStatutory: boolean;
  sortOrder: number;
  isActive: boolean;
  version: number;
}

export interface SaveSalaryComponentRequest {
  code: string;
  name: string;
  kind: SalaryComponentKind;
  calculationType: SalaryCalculationType;
  defaultValue: number;
  isTaxable: boolean;
  sortOrder: number;
  isActive: boolean;
  version: number | null;
  wageTreatment: WageTreatment;
}

/** A set of PF, ESI, EPS and EDLI rates (fractions: 0.12 is 12 %) and wage ceilings in force from a month. */
export interface StatutoryRateSetDto {
  effectiveFrom: string;
  pfWageCeiling: number;
  pfEmployeeRate: number;
  pfEmployerRate: number;
  esiWageCeiling: number;
  esiDisabilityWageCeiling: number;
  esiEmployeeRate: number;
  esiEmployerRate: number;
  epsWageCeiling: number;
  edliWageCeiling: number;
  epsRate: number;
  notes: string | null;
  version: number | null;
}

/** The defaults in force until a change is saved, and the changes saved. */
export interface StatutoryRatesDto {
  default: StatutoryRateSetDto;
  changes: StatutoryRateSetDto[];
}

export interface SaveStatutoryRatesRequest {
  pfWageCeiling: number;
  pfEmployeeRate: number;
  pfEmployerRate: number;
  esiWageCeiling: number;
  esiDisabilityWageCeiling: number;
  esiEmployeeRate: number;
  esiEmployerRate: number;
  epsWageCeiling: number;
  edliWageCeiling: number;
  epsRate: number;
  notes: string | null;
  version: number | null;
}

/** A state's minimum monthly wage for a staff category from a month; 0 means none from then on. */
export interface MinimumWageDto {
  stateCode: string;
  category: StaffCategory;
  effectiveFrom: string;
  monthlyWage: number;
  notes: string | null;
  version: number;
}

export interface SaveMinimumWageRequest {
  monthlyWage: number;
  notes: string | null;
  version: number | null;
}

export interface ProfessionalTaxBandDto {
  incomeFrom: number;
  incomeTo: number | null;
  amount: number;
  februaryAmount: number | null;
}

export interface ProfessionalTaxScheduleDto {
  stateCode: string;
  stateName: string;
  frequency: ProfessionalTaxFrequency;
  deductionMonths: number[];
  bands: ProfessionalTaxBandDto[];
  /** The version of the slabs, which are saved together. */
  version: number;
}

export interface SaveProfessionalTaxRequest {
  stateName: string;
  frequency: ProfessionalTaxFrequency;
  deductionMonths: number[];
  bands: ProfessionalTaxBandDto[];
  /** The slabs as they were shown; none for a state that has none. Slabs changed meanwhile are not replaced (REL-04). */
  version?: number;
}

export interface SalaryStructureLineInput {
  salaryComponentId: string;
  value: number;
}

/** How the month is paid against the attendance: loss of pay by the day (Monthly) or for every minute short (Hourly). */
export type PayBasis = 'Monthly' | 'Hourly';

export interface SaveSalaryStructureRequest {
  effectiveFrom: string;
  annualCtc: number | null;
  monthlyTds: number;
  pfApplicable: boolean;
  pfOnActualBasic: boolean;
  esiApplicable: boolean;
  professionalTaxState: string | null;
  notes: string | null;
  lines: SalaryStructureLineInput[];
  payBasis: PayBasis;
}

export interface SalaryStructureLineDto {
  salaryComponentId: string;
  code: string;
  name: string;
  kind: SalaryComponentKind;
  calculationType: SalaryCalculationType;
  value: number;
  monthlyAmount: number;
}

export interface SalaryStructureDto {
  id: string;
  employeeId: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  annualCtc: number | null;
  monthlyTds: number;
  pfApplicable: boolean;
  pfOnActualBasic: boolean;
  esiApplicable: boolean;
  professionalTaxState: string | null;
  notes: string | null;
  monthlyGross: number;
  lines: SalaryStructureLineDto[];
  payBasis: PayBasis;
}

export interface PayrollRunDto {
  id: string;
  year: number;
  month: number;
  status: PayrollRunStatus;
  employeeCount: number;
  totalGross: number;
  totalDeductions: number;
  totalNet: number;
  processedAt: string | null;
  approvedAt: string | null;
  paidOn: string | null;
  paymentReference: string | null;
  lockedAt: string | null;
  notes: string | null;
  payslipsWithErrors: number;
  version: number;
  /** When its bank file was first exported since it was approved: it is then reopened only once the bank has recalled the file. */
  bankFileExportedAt?: string | null;
}

export interface PayrollProcessResult {
  payslips: number;
  skipped: number;
  payslipsWithErrors: number;
  messages: string[];
}

export interface PayrollInputDto {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  kind: PayrollInputKind;
  componentCode: string;
  description: string;
  amount: number;
  source: PayrollInputSource;
  sourceReference: string | null;
}

export interface SavePayrollInputRequest {
  employeeId: string;
  kind: PayrollInputKind;
  componentCode: string | null;
  description: string;
  amount: number;
}

export interface PayslipListItem {
  id: string;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  departmentName: string | null;
  payableDays: number;
  lopDays: number;
  grossEarnings: number;
  totalDeductions: number;
  netPay: number;
  hasErrors: boolean;
  /** Paid below the minimum wage, or with none to be compared with, and no exception approved: the payroll cannot be approved. */
  minimumWageHeld: boolean;
  minimumWageShortfall: number;
  /** Could not be compared with a minimum wage (no designation, no state, no minimum set). */
  minimumWageUnchecked: boolean;
  overtimeMinutes: number;
  overtimeAmount: number;
}

export interface PayslipLineDto {
  code: string;
  name: string;
  fullAmount: number;
  amount: number;
  isStatutory: boolean;
}

/** One approved overtime request a payslip pays. */
export interface OvertimePayItem {
  requestId: string;
  /** The day worked, "yyyy-MM-dd". */
  workDate: string;
  approvedMinutes: number;
  /** What the attendance reader proves for the day (all the day's requests together, less what another payroll paid). */
  evidencedMinutes: number;
  /** The smaller of the two, in whole blocks. */
  paidMinutes: number;
  hourlyWage: number;
  multiplier: number;
  amount: number;
}

export interface PayslipDto {
  id: string;
  payrollRunId: string;
  runStatus: PayrollRunStatus;
  year: number;
  month: number;
  facilityName: string | null;
  employeeId: string;
  employeeCode: string;
  employeeName: string;
  designationName: string | null;
  departmentName: string | null;
  panMasked: string | null;
  uan: string | null;
  daysInMonth: number;
  payableDays: number;
  lopDays: number;
  missingAttendanceDays: number;
  earnings: PayslipLineDto[];
  deductions: PayslipLineDto[];
  grossEarnings: number;
  totalDeductions: number;
  netPay: number;
  pfWage: number;
  employerPf: number;
  esiWage: number;
  employerEsi: number;
  paymentMode: SalaryPaymentMode;
  bankAccountMasked: string | null;
  warnings: string[];
  hasErrors: boolean;
  minimumWageShortfall: number;
  minimumWageHeld: boolean;
  minimumWageUnchecked: boolean;
  payBasis: PayBasis;
  /** Minutes short of the schedule charged at the hourly rate (Hourly only; 0 on Monthly). */
  shortfallMinutes: number;
  overtimeMinutes: number;
  overtimeAmount: number;
  overtimeItems: OvertimePayItem[];
}

// ------------------------------------------------------------------ self-service

export interface MyProfileDto {
  employeeId: string;
  employeeCode: string;
  fullName: string;
  designationName: string | null;
  departmentName: string | null;
  employmentType: EmploymentType;
  status: EmployeeStatus;
  joiningDate: string;
  phone: string | null;
  email: string | null;
  reportingManagerName: string | null;
  biometricPin: string | null;
  paymentMode: SalaryPaymentMode;
  bankName: string | null;
  bankAccountMasked: string | null;
  bankIfscMasked: string | null;
  panMasked: string | null;
  uan: string | null;
  pfNumber: string | null;
  esiNumber: string | null;
  reportees: number;
}

export interface MyPayslipItem {
  id: string;
  year: number;
  month: number;
  grossEarnings: number;
  totalDeductions: number;
  netPay: number;
  status: PayrollRunStatus;
}

// ------------------------------------------------------------------ queries

export interface EmployeeFilters {
  search?: string;
  page?: number;
  departmentId?: string;
  designationId?: string;
  status?: EmployeeStatus;
  employmentType?: EmploymentType;
  includeSeparated?: boolean;
  sort?: string;
  desc?: boolean;
}

export interface CredentialFilters {
  search?: string;
  page?: number;
  expiringWithinDays?: number;
  type?: CredentialType;
  departmentId?: string;
}

export interface AttendanceFilters {
  from?: string;
  to?: string;
  employeeId?: string;
  departmentId?: string;
  status?: AttendanceStatus;
  page?: number;
  pageSize?: number;
}

export interface LeaveRequestFilters {
  status?: ApprovalStatus;
  employeeId?: string;
  from?: string;
  to?: string;
  page?: number;
  pageSize?: number;
}

export const hrKeys = {
  all: ['hr'] as const,
  employees: ['hr', 'employees'] as const,
  masters: ['hr', 'masters'] as const,
  credentials: ['hr', 'credentials'] as const,
  roster: ['hr', 'roster'] as const,
  devices: ['hr', 'devices'] as const,
  attendance: ['hr', 'attendance'] as const,
  leave: ['hr', 'leave'] as const,
  payroll: ['hr', 'payroll'] as const,
  overtime: ['hr', 'overtime'] as const,
  me: ['hr', 'me'] as const,
};

const MASTER_STALE = 5 * 60_000;

export const hrQueries = {
  employees: (filters: EmployeeFilters, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'employees', 'list', filters, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<EmployeeListItem>>('/api/v1/hr/employees', { query: { ...filters, pageSize }, signal }),
      placeholderData: keepPreviousData,
    }),
  employee: (id: string) =>
    queryOptions({
      queryKey: ['hr', 'employees', 'detail', id],
      queryFn: ({ signal }) => api.get<EmployeeDetail>(`/api/v1/hr/employees/${id}`, { signal }),
    }),
  designations: (includeInactive = false) =>
    queryOptions({
      queryKey: ['hr', 'masters', 'designations', includeInactive],
      queryFn: ({ signal }) =>
        api.get<DesignationDto[]>('/api/v1/hr/designations', { query: { includeInactive }, signal }),
      staleTime: MASTER_STALE,
    }),
  credentials: (filters: CredentialFilters) =>
    queryOptions({
      queryKey: ['hr', 'credentials', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<CredentialDto>>('/api/v1/hr/credentials', { query: { ...filters, pageSize: 25 }, signal }),
      placeholderData: keepPreviousData,
    }),
  employeeCredentials: (employeeId: string) =>
    queryOptions({
      queryKey: ['hr', 'credentials', 'employee', employeeId],
      queryFn: ({ signal }) => api.get<CredentialDto[]>(`/api/v1/hr/employees/${employeeId}/credentials`, { signal }),
    }),
  shifts: (includeInactive = false) =>
    queryOptions({
      queryKey: ['hr', 'masters', 'shifts', includeInactive],
      queryFn: ({ signal }) => api.get<ShiftDto[]>('/api/v1/hr/shifts', { query: { includeInactive }, signal }),
      staleTime: MASTER_STALE,
    }),
  roster: (from: string, to: string, departmentId?: string | null, employeeId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'roster', from, to, departmentId ?? 'all', employeeId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<RosterEntryDto[]>('/api/v1/hr/roster', { query: { from, to, departmentId, employeeId }, signal }),
    }),
  rosterBoard: (filters: RosterBoardFilters, pageSize = 50) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'board', filters, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<RosterBoardRowDto>>('/api/v1/hr/roster/board', { query: { ...filters, pageSize }, signal }),
      placeholderData: keepPreviousData,
    }),
  rosterPeriods: (from: string, to: string, departmentId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'periods', from, to, departmentId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<RosterPeriodDto[]>('/api/v1/hr/roster/periods', { query: { from, to, departmentId }, signal }),
    }),
  rosterReview: (periodId: string) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'periods', periodId, 'review'],
      queryFn: ({ signal }) => api.get<RosterPeriodReview>(`/api/v1/hr/roster/periods/${periodId}/review`, { signal }),
    }),
  rosterRevisions: (periodId: string) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'periods', periodId, 'revisions'],
      queryFn: ({ signal }) =>
        api.get<RosterRevisionDto[]>(`/api/v1/hr/roster/periods/${periodId}/revisions`, { signal }),
    }),
  rosterCoverage: (from: string, to: string, departmentId?: string | null, shortOnly = true) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'coverage', from, to, departmentId ?? 'all', shortOnly],
      queryFn: ({ signal }) =>
        api.get<CoverageDayDto[]>('/api/v1/hr/roster/coverage', {
          query: { from, to, departmentId, shortOnly },
          signal,
        }),
    }),
  coverageMinimums: (departmentId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'minimums', departmentId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<CoverageMinimumDto[]>('/api/v1/hr/roster/coverage/minimums', { query: { departmentId }, signal }),
    }),
  rosterRules: () =>
    queryOptions({
      queryKey: ['hr', 'roster', 'rules'],
      queryFn: ({ signal }) => api.get<RosterRulesDto[]>('/api/v1/hr/roster/rules', { signal }),
    }),
  rotations: (includeInactive = false) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'rotations', includeInactive],
      queryFn: ({ signal }) =>
        api.get<RotationPatternDto[]>('/api/v1/hr/roster/rotations', { query: { includeInactive }, signal }),
    }),
  rosterSwaps: (status?: RosterSwapStatus) =>
    queryOptions({
      queryKey: ['hr', 'roster', 'swaps', status ?? 'all'],
      queryFn: ({ signal }) => api.get<RosterSwapDto[]>('/api/v1/hr/roster/swaps', { query: { status }, signal }),
    }),
  devices: () =>
    queryOptions({
      queryKey: ['hr', 'devices'],
      queryFn: ({ signal }) => api.get<BiometricDeviceDto[]>('/api/v1/hr/biometric-devices', { signal }),
      refetchInterval: 60_000,
    }),
  /**
   * Who is enrolled on a terminal, read from it: the read holds the terminal for a few seconds, so it is made when the
   * screen opens or HR asks again, never in the background.
   */
  terminalUsers: (id: string) =>
    queryOptions({
      queryKey: [...hrKeys.devices, id, 'users'],
      queryFn: ({ signal }) => api.get<TerminalUsersResult>(`/api/v1/hr/biometric-devices/${id}/users`, { signal }),
      staleTime: Infinity,
      refetchOnWindowFocus: false,
      retry: false,
    }),
  terminalReading: () =>
    queryOptions({
      queryKey: ['hr', 'devices', 'reading'],
      queryFn: ({ signal }) => api.get<AttendanceTerminalReading>('/api/v1/hr/biometric-devices/reading', { signal }),
    }),
  attendance: (filters: AttendanceFilters) =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'days', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<AttendanceDayDto>>('/api/v1/hr/attendance', {
          query: { ...filters, pageSize: filters.pageSize ?? 50 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  /** The live board: refetched every minute, and at once when a terminal sends punches (see the board screen). */
  attendanceBoard: (departmentId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'board', departmentId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<AttendanceBoardDto>('/api/v1/hr/attendance/today', { query: { departmentId }, signal }),
      refetchInterval: 60_000,
      placeholderData: keepPreviousData,
    }),
  attendanceSummary: (year: number, month: number, departmentId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'summary', year, month, departmentId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<AttendanceSummaryRow[]>('/api/v1/hr/attendance/summary', {
          query: { year, month, departmentId },
          signal,
        }),
    }),
  punches: (from: string, to: string, employeeId?: string | null) =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'punches', from, to, employeeId ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<PunchDto[]>('/api/v1/hr/attendance/punches', { query: { from, to, employeeId }, signal }),
    }),
  unmatchedPins: () =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'unmatched-pins'],
      queryFn: ({ signal }) => api.get<UnmatchedPinDto[]>('/api/v1/hr/attendance/unmatched-pins', { signal }),
    }),
  regularisations: (status: ApprovalStatus | undefined, page = 1, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'attendance', 'regularisations', status ?? 'all', page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<RegularisationDto>>('/api/v1/hr/attendance/regularisations', {
          query: { status, page, pageSize },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  leaveTypes: (includeInactive = false) =>
    queryOptions({
      queryKey: ['hr', 'masters', 'leave-types', includeInactive],
      queryFn: ({ signal }) =>
        api.get<LeaveTypeDto[]>('/api/v1/hr/leave/types', { query: { includeInactive }, signal }),
      staleTime: MASTER_STALE,
    }),
  holidays: (year: number) =>
    queryOptions({
      queryKey: ['hr', 'masters', 'holidays', year],
      queryFn: ({ signal }) => api.get<HolidayDto[]>('/api/v1/hr/holidays', { query: { year }, signal }),
      staleTime: MASTER_STALE,
    }),
  leaveBalances: (employeeId: string, year: number) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'balances', employeeId, year],
      queryFn: ({ signal }) =>
        api.get<LeaveBalanceDto[]>('/api/v1/hr/leave/balances', { query: { employeeId, year }, signal }),
    }),
  /** Leave credits waiting for a second person (maker-checker slice 11). */
  pendingLeaveAdjustments: (employeeId: string) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'balances', employeeId, 'pending'],
      queryFn: ({ signal }) =>
        api.get<PendingLeaveAdjustment[]>('/api/v1/hr/leave/balances/pending', { query: { employeeId }, signal }),
    }),
  /** Leave paid out for this employee, in service and on leaving. */
  leaveEncashments: (employeeId: string) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'encashments', employeeId],
      queryFn: ({ signal }) =>
        api.get<LeaveEncashmentDto[]>('/api/v1/hr/leave/encashments', { query: { employeeId }, signal }),
    }),
  /** In-service encashments waiting for a second person. */
  pendingLeaveEncashments: (employeeId: string) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'encashments', employeeId, 'pending'],
      queryFn: ({ signal }) =>
        api.get<PendingLeaveEncashment[]>('/api/v1/hr/leave/encashments/pending', { query: { employeeId }, signal }),
    }),
  /** Per leave type that pays out in service: the cap, what was encashed and waits, and the most days now. */
  encashableLeave: (employeeId: string, year: number) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'encashments', employeeId, 'encashable', year],
      queryFn: ({ signal }) =>
        api.get<EncashableLeaveDto[]>('/api/v1/hr/leave/encashments/encashable', {
          query: { employeeId, year },
          signal,
        }),
    }),
  /** Changes to pay waiting for a second person: a run's inputs, or an employee's salary structure. */
  pendingPayChanges: (filter: { runId?: string; employeeId?: string }) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'pending', filter],
      queryFn: ({ signal }) =>
        api.get<PendingPayChange[]>('/api/v1/hr/payroll/pending-changes', { query: filter, signal }),
    }),
  leaveRequests: (filters: LeaveRequestFilters) =>
    queryOptions({
      queryKey: ['hr', 'leave', 'requests', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<LeaveRequestDto>>('/api/v1/hr/leave/requests', {
          query: { ...filters, pageSize: filters.pageSize ?? 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  components: () =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'components'],
      queryFn: ({ signal }) => api.get<SalaryComponentDto[]>('/api/v1/hr/payroll/components', { signal }),
      staleTime: MASTER_STALE,
    }),
  statutoryRates: () =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'statutory-rates'],
      queryFn: ({ signal }) => api.get<StatutoryRatesDto>('/api/v1/hr/payroll/statutory-rates', { signal }),
      staleTime: MASTER_STALE,
    }),
  minimumWages: () =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'minimum-wages'],
      queryFn: ({ signal }) => api.get<MinimumWageDto[]>('/api/v1/hr/payroll/minimum-wages', { signal }),
      staleTime: MASTER_STALE,
    }),
  professionalTax: () =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'professional-tax'],
      queryFn: ({ signal }) => api.get<ProfessionalTaxScheduleDto[]>('/api/v1/hr/payroll/professional-tax', { signal }),
      staleTime: MASTER_STALE,
    }),
  salaryStructures: (employeeId: string) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'structures', employeeId],
      queryFn: ({ signal }) =>
        api.get<SalaryStructureDto[]>(`/api/v1/hr/employees/${employeeId}/salary-structures`, { signal }),
    }),
  payrollRuns: (year: number | undefined, page = 1, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'runs', year ?? 'all', page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<PayrollRunDto>>('/api/v1/hr/payroll/runs', { query: { year, page, pageSize }, signal }),
      placeholderData: keepPreviousData,
    }),
  payrollRun: (id: string) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'run', id],
      queryFn: ({ signal }) => api.get<PayrollRunDto>(`/api/v1/hr/payroll/runs/${id}`, { signal }),
    }),
  payrollInputs: (runId: string) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'inputs', runId],
      queryFn: ({ signal }) => api.get<PayrollInputDto[]>(`/api/v1/hr/payroll/runs/${runId}/inputs`, { signal }),
    }),
  payslips: (runId: string, filters: { search?: string; errorsOnly?: boolean; page?: number; pageSize?: number }) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'payslips', runId, filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<PayslipListItem>>(`/api/v1/hr/payroll/runs/${runId}/payslips`, {
          query: { ...filters, pageSize: filters.pageSize ?? 50 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  payslip: (id: string) =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'payslip', id],
      queryFn: ({ signal }) => api.get<PayslipDto>(`/api/v1/hr/payroll/payslips/${id}`, { signal }),
    }),

  myProfile: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'profile'],
      queryFn: ({ signal }) => api.get<MyProfileDto>('/api/v1/hr/me/profile', { signal }),
      staleTime: 5 * 60_000,
    }),
  myRoster: (from: string, to: string) =>
    queryOptions({
      queryKey: ['hr', 'me', 'roster', from, to],
      queryFn: ({ signal }) => api.get<RosterEntryDto[]>('/api/v1/hr/me/roster', { query: { from, to }, signal }),
    }),
  mySwaps: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'swaps'],
      queryFn: ({ signal }) => api.get<RosterSwapDto[]>('/api/v1/hr/me/roster/swaps', { signal }),
    }),
  myColleagues: (from: string, to: string) =>
    queryOptions({
      queryKey: ['hr', 'me', 'colleagues', from, to],
      queryFn: ({ signal }) =>
        api.get<ColleagueDutyDto[]>('/api/v1/hr/me/roster/colleagues', { query: { from, to }, signal }),
    }),
  myAttendance: (from: string, to: string) =>
    queryOptions({
      queryKey: ['hr', 'me', 'attendance', from, to],
      queryFn: ({ signal }) => api.get<AttendanceDayDto[]>('/api/v1/hr/me/attendance', { query: { from, to }, signal }),
    }),
  myCredentials: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'credentials'],
      queryFn: ({ signal }) => api.get<CredentialDto[]>('/api/v1/hr/me/credentials', { signal }),
    }),
  myBalances: (year: number) =>
    queryOptions({
      queryKey: ['hr', 'me', 'balances', year],
      queryFn: ({ signal }) => api.get<LeaveBalanceDto[]>('/api/v1/hr/me/leave/balances', { query: { year }, signal }),
    }),
  myLeaveRequests: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'leave-requests'],
      queryFn: ({ signal }) => api.get<LeaveRequestDto[]>('/api/v1/hr/me/leave/requests', { signal }),
    }),
  myRegularisations: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'regularisations'],
      queryFn: ({ signal }) => api.get<RegularisationDto[]>('/api/v1/hr/me/attendance/regularisations', { signal }),
    }),
  myOvertime: (page = 1, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'me', 'overtime', page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<OvertimeRequestDto>>('/api/v1/hr/me/overtime', { query: { page, pageSize }, signal }),
      placeholderData: keepPreviousData,
    }),
  /** The first approval's queue (Operations), the oldest day first. */
  overtimeOperations: (page = 1, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'overtime', 'operations', page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<OvertimeRequestDto>>('/api/v1/hr/overtime/operations', {
          query: { page, pageSize },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  /** The second approval's queue (HR): what Operations approved, the oldest day first. */
  overtimeHr: (page = 1, pageSize = 25) =>
    queryOptions({
      queryKey: ['hr', 'overtime', 'hr', page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<OvertimeRequestDto>>('/api/v1/hr/overtime/hr', { query: { page, pageSize }, signal }),
      placeholderData: keepPreviousData,
    }),
  overtimeAll: (filters: OvertimeFilters) =>
    queryOptions({
      queryKey: ['hr', 'overtime', 'all', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<OvertimeRequestDto>>('/api/v1/hr/overtime', { query: { ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  overtimeReconciliation: (year: number, month: number) =>
    queryOptions({
      queryKey: ['hr', 'overtime', 'reconciliation', year, month],
      queryFn: ({ signal }) =>
        api.get<OvertimeReconciliationDto>('/api/v1/hr/overtime/reconciliation', { query: { year, month }, signal }),
    }),
  overtimePolicies: () =>
    queryOptions({
      queryKey: ['hr', 'payroll', 'overtime-policies'],
      queryFn: ({ signal }) => api.get<OvertimePoliciesDto>('/api/v1/hr/payroll/overtime-policies', { signal }),
      staleTime: MASTER_STALE,
    }),
  myPayslips: () =>
    queryOptions({
      queryKey: ['hr', 'me', 'payslips'],
      queryFn: ({ signal }) => api.get<MyPayslipItem[]>('/api/v1/hr/me/payslips', { signal }),
    }),
  myPayslip: (id: string) =>
    queryOptions({
      queryKey: ['hr', 'me', 'payslip', id],
      queryFn: ({ signal }) => api.get<PayslipDto>(`/api/v1/hr/me/payslips/${id}`, { signal }),
    }),
  teamLeave: (status?: ApprovalStatus) =>
    queryOptions({
      queryKey: ['hr', 'me', 'team-leave', status ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<LeaveRequestDto[]>('/api/v1/hr/me/team/leave-requests', { query: { status }, signal }),
    }),
  teamRegularisations: (status?: ApprovalStatus) =>
    queryOptions({
      queryKey: ['hr', 'me', 'team-regularisations', status ?? 'all'],
      queryFn: ({ signal }) =>
        api.get<RegularisationDto[]>('/api/v1/hr/me/team/regularisations', { query: { status }, signal }),
    }),
};

// ------------------------------------------------------------------ commands

export const hrApi = {
  createEmployee: (request: SaveEmployeeRequest) => api.post<EmployeeCreated>('/api/v1/hr/employees', request),
  /** 204, or 202 with the request a different payment mode waits in (the rest is saved). */
  updateEmployee: (id: string, request: SaveEmployeeRequest) =>
    api.put<ApprovalRequestDto | undefined>(`/api/v1/hr/employees/${id}`, request),
  /** 202: waits for someone else who approves payroll, never the employee (`hr.bank_details_own`). */
  updateBankDetails: (id: string, request: UpdateBankDetailsRequest) =>
    api.put<ApprovalRequestDto>(`/api/v1/hr/employees/${id}/bank-details`, request),
  separate: (id: string, request: SeparateEmployeeRequest) =>
    api.post<SeparationOutcome>(`/api/v1/hr/employees/${id}/separate`, request),
  saveDesignation: (id: string | null, request: SaveDesignationRequest) =>
    id
      ? api.put<void>(`/api/v1/hr/designations/${id}`, request)
      : api.post<unknown>('/api/v1/hr/designations', request),

  saveCredential: (employeeId: string, id: string | null, request: SaveCredentialRequest) =>
    id
      ? api.put<void>(`/api/v1/hr/credentials/${id}`, request)
      : api.post<unknown>(`/api/v1/hr/employees/${employeeId}/credentials`, request),
  deleteCredential: (id: string) => api.delete<void>(`/api/v1/hr/credentials/${id}`),

  saveShift: (id: string | null, request: SaveShiftRequest) =>
    id ? api.put<void>(`/api/v1/hr/shifts/${id}`, request) : api.post<unknown>('/api/v1/hr/shifts', request),
  checkRoster: (request: SaveRosterRequest) => api.post<RosterCheckResult>('/api/v1/hr/roster/check', request),
  saveRoster: (request: SaveRosterRequest) => api.put<RosterSaveResult>('/api/v1/hr/roster', request),
  copyRosterWeek: (request: CopyRosterWeekRequest) =>
    api.post<RosterSaveResult>('/api/v1/hr/roster/copy-week', request),
  deleteRosterEntry: (id: string, reason?: string | null) =>
    api.delete<void>(`/api/v1/hr/roster/${id}`, reason ? { query: { reason } } : undefined),
  createRosterPeriod: (request: CreateRosterPeriodRequest) => api.post<string>('/api/v1/hr/roster/periods', request),
  /** 422 `roster.publish_blocked` while a Block stands; `roster.publish_unacknowledged` for warnings or gaps without a reason. */
  publishRosterPeriod: (id: string, version: number, reason: string | null) =>
    api.post<RosterPeriodDto>(`/api/v1/hr/roster/periods/${id}/publish`, { version, reason }),
  lockRosterPeriod: (id: string, version: number) =>
    api.post<RosterPeriodDto>(`/api/v1/hr/roster/periods/${id}/lock`, { version }),
  applyRotation: (periodId: string, request: ApplyRotationRequest) =>
    api.post<RosterSaveResult>(`/api/v1/hr/roster/periods/${periodId}/rotation`, request),
  saveRotation: (id: string | null, request: SaveRotationPatternRequest) =>
    id
      ? api.put<void>(`/api/v1/hr/roster/rotations/${id}`, request)
      : api.post<string>('/api/v1/hr/roster/rotations', request),
  deleteRotation: (id: string) => api.delete<void>(`/api/v1/hr/roster/rotations/${id}`),
  saveRosterRules: (scope: string, request: SaveRosterRulesRequest) =>
    api.put<void>(`/api/v1/hr/roster/rules/${scope}`, request),
  clearRosterRules: (scope: string) => api.delete<void>(`/api/v1/hr/roster/rules/${scope}`),
  createCoverageMinimum: (request: {
    departmentId: string;
    shiftId: string;
    category: StaffCategory;
    minimum: number;
  }) => api.post<string>('/api/v1/hr/roster/coverage/minimums', request),
  updateCoverageMinimum: (id: string, minimum: number, version: number) =>
    api.put<void>(`/api/v1/hr/roster/coverage/minimums/${id}`, { minimum, version }),
  deleteCoverageMinimum: (id: string) => api.delete<void>(`/api/v1/hr/roster/coverage/minimums/${id}`),

  registerDevice: (request: SaveBiometricDeviceRequest) =>
    api.post<DeviceKeyIssued>('/api/v1/hr/biometric-devices', request),
  updateDevice: (id: string, request: SaveBiometricDeviceRequest) =>
    api.put<void>(`/api/v1/hr/biometric-devices/${id}`, request),
  rotateDeviceKey: (id: string) => api.post<DeviceKeyIssued>(`/api/v1/hr/biometric-devices/${id}/rotate-key`),
  readDevice: (id: string) => api.post<TerminalPullResult>(`/api/v1/hr/biometric-devices/${id}/read`),
  setDeviceClock: (id: string) => api.post<TerminalClockResult>(`/api/v1/hr/biometric-devices/${id}/set-clock`),
  trainingPunch: (id: string, pin: string) =>
    api.post<void>(`/api/v1/hr/biometric-devices/${id}/training-punch`, { pin }),

  computeAttendance: (from: string, to: string, employeeId?: string | null) =>
    api.post<ComputeAttendanceResult>('/api/v1/hr/attendance/compute', { from, to, employeeId: employeeId ?? null }),
  decideRegularisation: (id: string, approve: boolean, note: string | null) =>
    api.post<void>(`/api/v1/hr/attendance/regularisations/${id}/${approve ? 'approve' : 'reject'}`, { note }),
  requestRegularisation: (employeeId: string, request: RequestRegularisationRequest) =>
    api.post<string>(`/api/v1/hr/employees/${employeeId}/regularisations`, request),

  saveLeaveType: (id: string | null, request: SaveLeaveTypeRequest) =>
    id ? api.put<void>(`/api/v1/hr/leave/types/${id}`, request) : api.post<unknown>('/api/v1/hr/leave/types', request),
  addHoliday: (request: { date: string; name: string; kind: HolidayKind }) =>
    api.post<unknown>('/api/v1/hr/holidays', request),
  deleteHoliday: (id: string) => api.delete<void>(`/api/v1/hr/holidays/${id}`),
  creditLeave: (year: number) => api.post<CreditLeaveResult>('/api/v1/hr/leave/balances/credit', { year }),
  /** A debit: 204. A credit: 202, approved by someone else who approves leave. Never one's own (`hr.leave_own`). */
  adjustLeave: (request: AdjustLeaveBalanceRequest) =>
    api.post<ApprovalRequestDto | undefined>('/api/v1/hr/leave/balances/adjust', request),
  /** Always 202: approved by someone else who approves payroll, never the employee (`hr.pay_own`). */
  encashLeave: (request: EncashLeaveRequest) => api.post<ApprovalRequestDto>('/api/v1/hr/leave/encashments', request),
  applyLeave: (employeeId: string, request: ApplyLeaveRequest) =>
    api.post<string>(`/api/v1/hr/employees/${employeeId}/leave-requests`, request),
  decideLeave: (id: string, approve: boolean, note: string | null) =>
    api.post<void>(`/api/v1/hr/leave/requests/${id}/${approve ? 'approve' : 'reject'}`, { note }),
  cancelLeave: (id: string, reason: string) => api.post<void>(`/api/v1/hr/leave/requests/${id}/cancel`, { reason }),

  saveComponent: (id: string | null, request: SaveSalaryComponentRequest) =>
    id
      ? api.put<void>(`/api/v1/hr/payroll/components/${id}`, request)
      : api.post<unknown>('/api/v1/hr/payroll/components', request),
  /** The effective date is the first of a month (yyyy-MM-01). Rates are fractions. */
  saveStatutoryRates: (effectiveFrom: string, request: SaveStatutoryRatesRequest) =>
    api.put<void>(`/api/v1/hr/payroll/statutory-rates/${effectiveFrom}`, request),
  /** Made at once (nothing back), or asked for a second payroll approver (the request): a lowered minimum, or one for a payroll not yet approved. */
  saveMinimumWage: (
    stateCode: string,
    category: StaffCategory,
    effectiveFrom: string,
    request: SaveMinimumWageRequest,
  ) =>
    api.put<ApprovalRequestDto | undefined>(
      `/api/v1/hr/payroll/minimum-wages/${encodeURIComponent(stateCode)}/${category}/${effectiveFrom}`,
      request,
    ),
  saveProfessionalTax: (stateCode: string, request: SaveProfessionalTaxRequest) =>
    api.put<void>(`/api/v1/hr/payroll/professional-tax/${encodeURIComponent(stateCode)}`, request),
  /** 202: a revision waits for someone else who approves payroll; nobody revises their own (`hr.pay_own`). */
  createSalaryStructure: (employeeId: string, request: SaveSalaryStructureRequest) =>
    api.post<ApprovalRequestDto>(`/api/v1/hr/employees/${employeeId}/salary-structures`, request),

  createRun: (request: { year: number; month: number; notes: string | null }) =>
    api.post<string>('/api/v1/hr/payroll/runs', request),
  deleteRun: (id: string) => api.delete<void>(`/api/v1/hr/payroll/runs/${id}`),
  processRun: (id: string) => api.post<PayrollProcessResult>(`/api/v1/hr/payroll/runs/${id}/process`),
  approveRun: (id: string) => api.post<void>(`/api/v1/hr/payroll/runs/${id}/approve`),
  reopenRun: (id: string, reason: string, bankFileRecalled = false) =>
    api.post<void>(`/api/v1/hr/payroll/runs/${id}/reopen`, { reason, bankFileRecalled }),
  markRunPaid: (id: string, paidOn: string, reference: string) =>
    api.post<void>(`/api/v1/hr/payroll/runs/${id}/mark-paid`, { paidOn, reference }),
  lockRun: (id: string) => api.post<void>(`/api/v1/hr/payroll/runs/${id}/lock`),
  bankTransferFile: (id: string) => api.blob(`/api/v1/hr/payroll/runs/${id}/bank-transfer.csv`, { timeoutMs: 120_000 }),
  /** A deduction: 201 with its id. An earning or override: 202 with the request. Never one's own pay (`hr.pay_own`). */
  addInput: (runId: string, request: SavePayrollInputRequest) =>
    api.post<string | ApprovalRequestDto>(`/api/v1/hr/payroll/runs/${runId}/inputs`, request),
  /** A file with an earning in it waits as a whole (202, `approval` set); deductions only are imported at once. */
  importInputs: (runId: string, csv: string) =>
    api.post<{ imported: number; approval?: ApprovalRequestDto | null }>(
      `/api/v1/hr/payroll/runs/${runId}/inputs/import`,
      {
        csv,
      },
    ),
  /** 204, or 202 for a deduction another module posted or another person entered. */
  deleteInput: (inputId: string) => api.delete<ApprovalRequestDto | undefined>(`/api/v1/hr/payroll/inputs/${inputId}`),

  raiseOvertimeOnBehalf: (request: RaiseOvertimeOnBehalfRequest) => api.post<string>('/api/v1/hr/overtime', request),
  /** Operations' decision is the first stage, HR's the second; a rejection needs its reason (at least 10 characters). */
  decideOvertime: (stage: OvertimeStage, id: string, approve: boolean, text: string | null) =>
    api.post<void>(
      `/api/v1/hr/overtime/${id}/${stage === 'Operations' ? 'operations' : 'hr'}/${approve ? 'approve' : 'reject'}`,
      approve ? { note: text } : { reason: text },
    ),
  /** The effective date is the first of a month; a version is added, never edited. */
  addOvertimePolicy: (request: AddOvertimePolicyRequest) =>
    api.post<OvertimePolicyDto>('/api/v1/hr/payroll/overtime-policies', request),

  myApplyLeave: (request: ApplyLeaveRequest) => api.post<string>('/api/v1/hr/me/leave/requests', request),
  myCancelLeave: (id: string, reason: string) =>
    api.post<void>(`/api/v1/hr/me/leave/requests/${id}/cancel`, { reason }),
  myRequestRegularisation: (request: RequestRegularisationRequest) =>
    api.post<string>('/api/v1/hr/me/attendance/regularisations', request),
  myCancelRegularisation: (id: string) => api.post<void>(`/api/v1/hr/me/attendance/regularisations/${id}/cancel`),
  myRaiseOvertime: (request: RaiseOvertimeRequest) => api.post<string>('/api/v1/hr/me/overtime', request),
  myCancelOvertime: (id: string) => api.post<void>(`/api/v1/hr/me/overtime/${id}/cancel`),
  myAskSwap: (request: CreateRosterSwapRequest) => api.post<string>('/api/v1/hr/me/roster/swaps', request),
  myAnswerSwap: (id: string, answer: 'accept' | 'decline' | 'cancel', version: number, note: string | null = null) =>
    api.post<void>(`/api/v1/hr/me/roster/swaps/${id}/${answer}`, { version, note }),
  teamDecideLeave: (id: string, approve: boolean, note: string | null) =>
    api.post<void>(`/api/v1/hr/me/team/leave-requests/${id}/${approve ? 'approve' : 'reject'}`, { note }),
  teamDecideRegularisation: (id: string, approve: boolean, note: string | null) =>
    api.post<void>(`/api/v1/hr/me/team/regularisations/${id}/${approve ? 'approve' : 'reject'}`, { note }),
};
