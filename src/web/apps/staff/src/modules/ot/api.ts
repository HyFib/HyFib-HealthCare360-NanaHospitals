import { isApiError, type Gender, type LookupItem, type PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { PatientSummary } from '@/modules/patients/api';
import type { ChargeOutcome, ChargeStatus } from './shared/types';

// ---------------------------------------------------------------- enums (JSON strings, as declared on the server)

export const THEATRE_TYPES = ['Major', 'Minor', 'Cardiac', 'Ortho', 'Emergency'] as const;
export type TheatreType = (typeof THEATRE_TYPES)[number];

export const ANAESTHESIA_TYPES = ['GA', 'Spinal', 'Epidural', 'Regional', 'Local', 'Sedation', 'Topical'] as const;
export type AnaesthesiaType = (typeof ANAESTHESIA_TYPES)[number];

/** Local and topical anaesthesia are given by the surgeon; every other technique needs a named anaesthetist (as on the server). */
export const givenBySurgeon = (type: AnaesthesiaType): boolean => type === 'Local' || type === 'Topical';

export const SURGERY_PRIORITIES = ['Elective', 'Urgent', 'Emergency'] as const;
export type SurgeryPriority = (typeof SURGERY_PRIORITIES)[number];

export const SURGERY_STATUSES = [
  'Requested',
  'Scheduled',
  'InPreOp',
  'InProgress',
  'Completed',
  'Cancelled',
  'Postponed',
] as const;
export type SurgeryStatus = (typeof SURGERY_STATUSES)[number];

export const LATERALITIES = ['NotApplicable', 'Left', 'Right', 'Bilateral'] as const;
export type Laterality = (typeof LATERALITIES)[number];

export type ChecklistItemState = 'Pending' | 'Done' | 'NotApplicable';

export const SAFETY_PHASES = ['SignIn', 'TimeOut', 'SignOut'] as const;
export type SafetyPhase = (typeof SAFETY_PHASES)[number];

export const ASA_GRADES = ['I', 'II', 'III', 'IV', 'V', 'VI'] as const;
export type AsaGrade = (typeof ASA_GRADES)[number];

export const OXYGEN_DELIVERIES = ['RoomAir', 'NasalCannula', 'FaceMask', 'VenturiMask', 'NonRebreatherMask'] as const;
export type OxygenDelivery = (typeof OXYGEN_DELIVERIES)[number];

/** AVPU. */
export const CONSCIOUSNESS_LEVELS = ['Alert', 'Voice', 'Pain', 'Unresponsive'] as const;
export type RecoveryConsciousness = (typeof CONSCIOUSNESS_LEVELS)[number];

export const BREATHING = ['DeepBreathAndCough', 'Limited', 'Apnoeic'] as const;
export type RecoveryBreathing = (typeof BREATHING)[number];

export const PONV = ['None', 'Nausea', 'Vomiting'] as const;
export type Ponv = (typeof PONV)[number];

export const RECOVERY_DESTINATIONS = ['Ward', 'Icu', 'Hdu'] as const;
export type RecoveryDestination = (typeof RECOVERY_DESTINATIONS)[number];

export type AldreteSign = 'Activity' | 'Respiration' | 'Circulation' | 'Consciousness' | 'OxygenSaturation';

export const AIRWAY_DEVICES = ['None', 'FaceMask', 'SupraglotticAirway', 'EndotrachealTube', 'Tracheostomy'] as const;
export type AirwayDevice = (typeof AIRWAY_DEVICES)[number];

export const SPECIMEN_DESTINATIONS = ['Histopathology', 'Microbiology', 'Cytology', 'FrozenSection', 'Other'] as const;
export type SpecimenDestination = (typeof SPECIMEN_DESTINATIONS)[number];

export const COUNT_CATEGORIES = ['Swabs', 'Needles', 'Instruments'] as const;
export type CountCategory = (typeof COUNT_CATEGORIES)[number];

export const COUNT_STAGES = ['Initial', 'Additional', 'Final'] as const;
export type CountStage = (typeof COUNT_STAGES)[number];

export const DISCREPANCY_RESOLUTIONS = ['Found', 'XrayNoRetainedItem', 'RetainedItem'] as const;
export type DiscrepancyResolution = (typeof DISCREPANCY_RESOLUTIONS)[number];

/** Harm graded as NABH incident reporting grades it (server `IncidentHarm`). */
export const INCIDENT_HARMS = ['NearMiss', 'NoHarm', 'Mild', 'Moderate', 'Severe', 'Death'] as const;
export type IncidentHarm = (typeof INCIDENT_HARMS)[number];

export const MATERIAL_KINDS = ['Implant', 'Consumable'] as const;
export type MaterialKind = (typeof MATERIAL_KINDS)[number];

export type ConflictKind = 'Theatre' | 'Surgeon' | 'Anaesthetist' | 'Patient' | 'Assistant' | 'Nurse';

// ---------------------------------------------------------------- theatres, calendar, utilisation

export interface TheatreDto {
  id: string;
  code: string;
  name: string;
  type: TheatreType;
  equipment: string[];
  location: string | null;
  displayOrder: number;
  isActive: boolean;
  version: number;
}

export interface SaveTheatreRequest {
  code: string;
  name: string;
  type: TheatreType;
  equipment: string[] | null;
  location: string | null;
  displayOrder: number;
  isActive: boolean;
  version: number | null;
}

export interface OtCalendarBooking {
  id: string;
  bookingNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  gender: Gender;
  age: string | null;
  procedureName: string;
  laterality: Laterality;
  priority: SurgeryPriority;
  status: SurgeryStatus;
  theatreId: string | null;
  start: string | null;
  end: string | null;
  surgeonId: string | null;
  surgeonName: string | null;
  anaesthetistName: string | null;
  anaesthesiaType: AnaesthesiaType;
  signInDone: boolean;
  timeOutDone: boolean;
  signOutDone: boolean;
}

export interface OtCalendarTheatre {
  theatreId: string;
  code: string;
  name: string;
  type: TheatreType;
  bookings: OtCalendarBooking[];
}

export interface OtCalendar {
  from: string;
  to: string;
  theatres: OtCalendarTheatre[];
  awaitingSlot: OtCalendarBooking[];
}

export interface TheatreUtilisation {
  theatreId: string;
  casesCompleted: number;
  casesCancelled: number;
  casesPostponed: number;
  bookedMinutes: number;
  actualMinutes: number;
  actualToBookedPercent: number | null;
  availableMinutes: number;
  utilisationPercent: number | null;
  firstCases: number;
  firstCasesOnTime: number;
  firstCaseOnTimePercent: number | null;
  averageTurnoverMinutes: number | null;
}

export interface OtUtilisationRow {
  theatreId: string;
  code: string;
  name: string;
  metrics: TheatreUtilisation;
}

export interface OtUtilisationReport {
  from: string;
  to: string;
  minutesPerDay: number;
  theatres: OtUtilisationRow[];
}

export interface ImplantTraceItem {
  materialId: string;
  surgeryBookingId: string;
  bookingNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  phone: string | null;
  itemName: string;
  manufacturer: string | null;
  lotNumber: string | null;
  serialNumber: string | null;
  recordedAt: string;
}

// ---------------------------------------------------------------- bookings

export interface SurgeryListItem {
  id: string;
  bookingNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  gender: Gender;
  age: string | null;
  procedureName: string;
  laterality: Laterality;
  priority: SurgeryPriority;
  status: SurgeryStatus;
  theatreId: string | null;
  theatreCode: string | null;
  scheduledStart: string | null;
  scheduledEnd: string | null;
  preferredDate: string | null;
  surgeonId: string | null;
  surgeonName: string | null;
  anaesthesiaType: AnaesthesiaType;
  signInDone: boolean;
  timeOutDone: boolean;
  signOutDone: boolean;
  chargeStatus: ChargeStatus;
  /** Between the WHO Sign-out and the discharge from recovery. */
  inRecovery?: boolean;
}

export interface ChecklistItemDto {
  key: string;
  text: string;
  allowsNotApplicable: boolean;
  state: ChecklistItemState;
  remarks: string | null;
  recordedBy: string | null;
  recordedAt: string | null;
}

export interface SafetyPhaseDto {
  phase: SafetyPhase;
  isComplete: boolean;
  completedAt: string | null;
  items: ChecklistItemDto[];
}

/** The consents an operation needs (server `SurgicalConsentKind`): to the procedure, and to anaesthesia unless local or topical. */
export type SurgicalConsentKind = 'Procedure' | 'Anaesthesia';

/**
 * Where one consent stands (server `SurgicalConsentState`), counted from the booking. `Withdrawn` and `Refused` are the
 * patient's latest word, their "no": a consent given before it does not count, and no emergency waiver stands against it.
 * A withdrawal since the booking counts whenever the consent withdrawn was given. `OtherOperation`: given since the
 * booking, but another operation's incision relied on it.
 */
export type SurgicalConsentState =
  'Recorded' | 'Missing' | 'BeforeBooking' | 'Withdrawn' | 'Refused' | 'NotNeeded' | 'OtherOperation';

/** A consent of the patient's as the front office recorded it. */
export interface ConsentOnRecord {
  id: string;
  kind: SurgicalConsentKind;
  granted: boolean;
  capturedAt: string;
  revokedAt: string | null;
  /** Who recorded it, as their account names them; null when it is not known. */
  capturedByName: string | null;
  /** The signed consent form is attached to the record. */
  signedFormAttached: boolean;
  /**
   * Another operation whose incision relied on this consent, which does not count for this one: its booking number, or
   * "another branch" when it is another branch's (server `SurgicalConsent.AnotherBranch`).
   */
  reliedOnBy: string | null;
}

/**
 * The patient's latest refusal of a consent recorded before the operation was booked (server `EarlierRefusal`), carried
 * while nothing of that kind is recorded since. Shown, never blocking: it changes no state and no gate.
 */
export interface EarlierRefusal {
  consentId: string;
  recordedAt: string;
  /** Who recorded it, as their account names them; null when it is not known. */
  recordedByName: string | null;
}

export interface SurgicalConsentCheck {
  kind: SurgicalConsentKind;
  state: SurgicalConsentState;
  /** The record that says so: the consent in force, the refusal, the withdrawn or the earlier consent; none when missing. */
  consent: ConsentOnRecord | null;
  /** The patient's latest refusal of it recorded before the booking, while nothing is recorded since; else null. */
  earlierRefusal?: EarlierRefusal | null;
}

/** An emergency operation going ahead without consent: the operating surgeon, the second doctor who agreed, and why. */
export interface SurgicalConsentWaiver {
  at: string;
  surgeonUserId: string | null;
  surgeonName: string;
  concurringUserId: string | null;
  concurringName: string;
  reason: string;
}

/** The patient's consent to the operation as the theatre's gates read it (server `SurgicalConsentDto`). */
export interface SurgicalConsentDto {
  /**
   * The gates open: the consents are recorded, or waived in an emergency while the booking is still one and the patient
   * has not said no since (refused, or withdrawn a consent).
   */
  satisfied: boolean;
  /** Every consent needed is recorded. */
  recorded: boolean;
  /** The booking: a consent counts from then. */
  since: string;
  checks: SurgicalConsentCheck[];
  /** The emergency waiver on the booking (it stands only while the booking is an emergency and the patient has not said no). */
  waiver: SurgicalConsentWaiver | null;
  /** The consents the incision relied on. */
  procedureConsentId: string | null;
  anaesthesiaConsentId: string | null;
  /** The patient's latest word since the booking on a consent needed is a refusal: no emergency waiver overrides it. */
  refused: boolean;
  /** The patient's latest word since the booking on a consent needed is "no": a refusal or a withdrawal (see `saidNoConsent`). */
  saidNo: boolean;
  /** The WHO Sign-in was done under anaesthesia given by an anaesthetist: the consent to anaesthesia stays needed. */
  anaesthesiaConsentRequiredAtSignIn: boolean;
}

/** The operating surgeon goes ahead without consent in an emergency; a second doctor agrees at this screen. */
export interface WaiveSurgicalConsentRequest {
  /** The clinical reason the operation cannot wait (at least 10 characters). */
  reason: string;
  /** From `POST /api/v1/auth/witness`, purpose `ot.consent_waiver`, by the second doctor at this screen. */
  concurringDoctorConfirmationId: string;
}

export interface SurgeryDetail {
  id: string;
  bookingNumber: string;
  patient: PatientSummary | null;
  patientId: string;
  admissionId: string | null;
  visitId: string | null;
  orderItemId: string | null;
  procedureServiceItemId: string | null;
  procedureCode: string | null;
  procedureName: string;
  laterality: Laterality;
  diagnosis: string | null;
  surgeonId: string | null;
  surgeonName: string | null;
  assistantIds: string[];
  anaesthetistId: string | null;
  anaesthetistName: string | null;
  anaesthesiaType: AnaesthesiaType;
  priority: SurgeryPriority;
  preferredDate: string | null;
  theatreId: string | null;
  theatreName: string | null;
  scheduledStart: string | null;
  scheduledEnd: string | null;
  status: SurgeryStatus;
  receivedInPreOpAt: string | null;
  inRoomAt: string | null;
  startedAt: string | null;
  completedAt: string | null;
  preOpComplete: boolean;
  preOpChecklist: ChecklistItemDto[];
  safetyChecklist: SafetyPhaseDto[];
  notes: string | null;
  cancelReason: string | null;
  postponeReason: string | null;
  postponeCount: number;
  chargeStatus: ChargeStatus;
  chargeError: string | null;
  version: number;
  /** The assisting nurse / OT in-charge (a nurse or OT technician from the practitioner master). */
  nurseId: string | null;
  nurseName: string | null;
  /** The level or digit operated on (a spinal level, a finger, a tooth), where a side alone does not say where. */
  siteLevel?: string | null;
  /** A side or level is booked: the site is marked by the surgeon, never "not applicable". */
  siteMarkingRequired?: boolean;
  counts?: SurgicalCount[] | null;
  countTallies?: CountTally[] | null;
  countDiscrepancies?: CountDiscrepancy[] | null;
  /** WHO checklist phases voided by a change of side or procedure after the Sign-in. */
  checklistVoids?: ChecklistVoid[] | null;
  /** Between the WHO Sign-out and the discharge from recovery: shown as "In recovery". */
  inRecovery?: boolean;
  recoveryDischargedAt?: string | null;
  recoveryDestination?: RecoveryDestination | null;
  /** The patient's consent to the operation: what the consent item, the Sign-in, the Time-out and the incision need. */
  consent?: SurgicalConsentDto | null;
  /** The hospital has marked this procedure as needing no counts: the Sign-out may mark them not applicable. */
  countsNotApplicableAllowed?: boolean;
  /** The Sign-out was recorded with no counts for a procedure that needs them: the operating surgeon's clinical reason. */
  countsWaivedReason?: string | null;
  countsWaivedByName?: string | null;
  countsWaivedAt?: string | null;
}

/** One count, by one member of the theatre team and witnessed by a second at the same screen. */
export interface SurgicalCount {
  id: string;
  category: CountCategory;
  stage: CountStage;
  number: number;
  countedByUserId: string | null;
  countedByName: string;
  witnessUserId: string;
  witnessName: string;
  at: string;
  remarks: string | null;
}

/** A category's counts so far: what is expected back, and whether the final count tallies. */
export interface CountTally {
  category: CountCategory;
  initial: number | null;
  added: number;
  final: number | null;
  expected: number | null;
  isFinal: boolean;
  tallies: boolean;
}

/** A final count that did not tally; open until it is settled, and the Sign-out waits for it. */
export interface CountDiscrepancy {
  id: string;
  category: CountCategory;
  expected: number;
  counted: number;
  finalCountId: string;
  openedAt: string;
  resolution: DiscrepancyResolution | null;
  resolutionNote: string | null;
  xrayResult: string | null;
  incidentId: string | null;
  incidentNumber: string | null;
  resolvedByUserId: string | null;
  resolvedByName: string | null;
  resolvedAt: string | null;
  isOpen: boolean;
}

export interface ChecklistVoid {
  at: string;
  byUserId: string | null;
  byName: string;
  reason: string;
  before: string;
  after: string;
  phases: SafetyPhase[];
}

export interface RecordSurgicalCountRequest {
  category: CountCategory;
  stage: CountStage;
  number: number;
  /** From `POST /api/v1/auth/witness`, purpose `ot.count`, by the second member of the team at this screen. */
  witnessConfirmationId: string;
  remarks: string | null;
}

export interface ResolveCountDiscrepancyRequest {
  resolution: DiscrepancyResolution;
  note: string;
  xrayResult: string | null;
  harm: IncidentHarm | null;
}

export interface CountDiscrepancyResolved {
  discrepancyId: string;
  resolution: DiscrepancyResolution;
  incidentId: string | null;
  incidentNumber: string | null;
}

/** A correction of a line after the operation started: waits for the OT in-charge; 0 says the item was not used. */
export interface CorrectSurgeryMaterialRequest {
  lotNumber: string | null;
  serialNumber: string | null;
  expiryDate: string | null;
  quantity: number;
  reason: string;
}

export interface PendingMaterialCorrection {
  approvalId: string;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

export interface CreateSurgeryBookingRequest {
  patientId: string;
  admissionId: string | null;
  visitId: string | null;
  procedureServiceItemId: string | null;
  procedureCode: string | null;
  procedureName: string;
  laterality: Laterality;
  diagnosis: string | null;
  surgeonId: string | null;
  assistantIds: string[] | null;
  anaesthetistId: string | null;
  anaesthesiaType: AnaesthesiaType;
  priority: SurgeryPriority;
  preferredDate: string | null;
  theatreId: string | null;
  scheduledStart: string | null;
  scheduledEnd: string | null;
  notes: string | null;
  nurseId: string | null;
  siteLevel?: string | null;
}

export interface UpdateSurgeryPlanRequest {
  procedureServiceItemId: string | null;
  procedureCode: string | null;
  procedureName: string;
  laterality: Laterality;
  diagnosis: string | null;
  surgeonId: string | null;
  assistantIds: string[] | null;
  anaesthetistId: string | null;
  anaesthesiaType: AnaesthesiaType;
  priority: SurgeryPriority;
  preferredDate: string | null;
  notes: string | null;
  version: number;
  nurseId: string | null;
  siteLevel?: string | null;
  /** Required when the side, level or procedure changes after the WHO Sign-in (operating surgeon or anaesthetist only). */
  changeReason?: string | null;
}

export interface ScheduleSurgeryRequest {
  theatreId: string;
  scheduledStart: string;
  scheduledEnd: string;
  version: number;
}

export interface SurgeryCreated {
  id: string;
  bookingNumber: string;
  status: SurgeryStatus;
}

export interface ChecklistInput {
  key: string;
  state: ChecklistItemState;
  remarks: string | null;
}

/** One booking the chosen slot collides with (409 `surgery.slot_conflict`, in `data`). */
export interface SchedulingConflict {
  bookingId: string;
  kind: ConflictKind;
  start: string;
  end: string;
}

// ---------------------------------------------------------------- clinical records

/** One row of the recovery chart. */
export interface RecoveryObservation {
  id: string;
  at: string;
  heartRate: number | null;
  systolic: number | null;
  diastolic: number | null;
  spO2: number | null;
  onOxygen: boolean;
  respiratoryRate: number | null;
  temperatureC: number | null;
  consciousness: RecoveryConsciousness | null;
  breathing: RecoveryBreathing | null;
  limbsMoving: number | null;
  painScore: number | null;
  ponv: Ponv | null;
  recordedByName: string;
}

export interface AldreteComponent {
  sign: AldreteSign;
  points: number | null;
  missing: string | null;
}

/** The modified Aldrete score of the latest observations; `wardBlockedBy` says why the ward waits (null when it need not). */
export interface RecoveryScore {
  components: AldreteComponent[];
  total: number | null;
  at: string | null;
  missing: string[];
  meetsWardDischarge: boolean;
  wardBlockedBy: string | null;
}

export interface RecoveryRecordDto {
  id: string;
  surgeryBookingId: string;
  patientId: string;
  receivedAt: string;
  receivedByName: string;
  airway: AirwayDevice;
  oxygen: OxygenDelivery;
  oxygenLitresPerMinute: number | null;
  preAnaesthesiaSystolic: number | null;
  notes: string | null;
  handoverRequired: boolean;
  handoverAt: string | null;
  handedOverByName: string | null;
  handoverConfirmedAtScreen: boolean;
  handoverNotes: string | null;
  observations: RecoveryObservation[];
  score: RecoveryScore;
  dischargedAt: string | null;
  destination: RecoveryDestination | null;
  dischargeScore: number | null;
  dischargedByName: string | null;
  overrideReason: string | null;
  overrideByName: string | null;
  version: number;
}

export interface ReceiveInRecoveryRequest {
  airway: AirwayDevice;
  oxygen: OxygenDelivery;
  oxygenLitresPerMinute: number | null;
  preAnaesthesiaSystolic: number | null;
  receivedAt?: string | null;
  notes?: string | null;
}

export interface AddRecoveryObservationRequest {
  heartRate: number | null;
  systolic: number | null;
  diastolic: number | null;
  spO2: number | null;
  onOxygen: boolean;
  respiratoryRate: number | null;
  temperatureC: number | null;
  consciousness: RecoveryConsciousness | null;
  breathing: RecoveryBreathing | null;
  limbsMoving: number | null;
  painScore: number | null;
  ponv: Ponv | null;
  at?: string | null;
}

export interface AnaesthesiaVitals {
  at: string;
  heartRate: number | null;
  systolic: number | null;
  diastolic: number | null;
  spO2: number | null;
  etCo2: number | null;
  temperatureC: number | null;
  respiratoryRate: number | null;
}

export interface AnaesthesiaDrug {
  at: string;
  drug: string;
  dose: string;
  route: string | null;
}

export interface AnaesthesiaFluid {
  at: string;
  fluid: string;
  volumeMl: number;
}

export interface AnaesthesiaRecordDto {
  id: string;
  surgeryBookingId: string;
  patientId: string;
  anaesthetistId: string | null;
  asaGrade: AsaGrade | null;
  asaEmergency: boolean;
  technique: AnaesthesiaType;
  airway: AirwayDevice;
  airwayNotes: string | null;
  anaesthesiaStartAt: string | null;
  anaesthesiaEndAt: string | null;
  vitals: AnaesthesiaVitals[];
  drugs: AnaesthesiaDrug[];
  fluids: AnaesthesiaFluid[];
  estimatedBloodLossMl: number | null;
  urineOutputMl: number | null;
  complications: string | null;
  recoveryNotes: string | null;
  signedAt: string | null;
  signedByName: string | null;
  version: number;
}

export interface SaveAnaesthesiaRecordRequest {
  asaGrade: AsaGrade | null;
  asaEmergency: boolean;
  technique: AnaesthesiaType;
  airway: AirwayDevice;
  airwayNotes: string | null;
  anaesthesiaStartAt: string | null;
  anaesthesiaEndAt: string | null;
  drugs: AnaesthesiaDrug[] | null;
  fluids: AnaesthesiaFluid[] | null;
  estimatedBloodLossMl: number | null;
  urineOutputMl: number | null;
  complications: string | null;
  recoveryNotes: string | null;
  sign: boolean;
  version: number | null;
}

export interface SurgicalSpecimen {
  description: string;
  sentTo: SpecimenDestination;
  label: string | null;
}

export interface OperationNoteDto {
  id: string;
  surgeryBookingId: string;
  patientId: string;
  surgeonId: string | null;
  preOperativeDiagnosis: string | null;
  postOperativeDiagnosis: string | null;
  procedurePerformed: string;
  findings: string | null;
  procedureDetails: string | null;
  specimens: SurgicalSpecimen[];
  drains: string | null;
  estimatedBloodLossMl: number | null;
  complications: string | null;
  postOpOrders: string | null;
  signedAt: string | null;
  signedByName: string | null;
  version: number;
}

export interface SaveOperationNoteRequest {
  preOperativeDiagnosis: string | null;
  postOperativeDiagnosis: string | null;
  procedurePerformed: string;
  findings: string | null;
  procedureDetails: string | null;
  specimens: SurgicalSpecimen[] | null;
  drains: string | null;
  estimatedBloodLossMl: number | null;
  complications: string | null;
  postOpOrders: string | null;
  sign: boolean;
  version: number | null;
}

export interface SurgeryMaterialDto {
  id: string;
  kind: MaterialKind;
  supplyItemId: string | null;
  itemName: string;
  manufacturer: string | null;
  lotNumber: string | null;
  serialNumber: string | null;
  expiryDate: string | null;
  quantity: number;
  unitPrice: number;
  amount: number;
  recordedByName: string | null;
  recordedAt: string;
  chargeStatus: ChargeStatus;
  chargeError: string | null;
  /** What the bill says of the item (NPPA): from the item master for an OT store item, from the pack for a consignment one. */
  brand: string | null;
  specification: string | null;
  /** The MRP of a unit printed on the pack: the lowest of the batches issued, or as typed for a consignment item. */
  mrp: number | null;
  /** The NPPA ceiling price of a unit of a price-controlled implant. */
  ceilingPrice: number | null;
  /** The line this one corrects; the original is kept, superseded. */
  correctsMaterialId?: string | null;
  /** When an approved correction replaced this line (its charge withdrawn, its stock returned). */
  supersededAt?: string | null;
  supersededByMaterialId?: string | null;
  correctionReason?: string | null;
  correctionRequestedByName?: string | null;
  correctionApprovedByName?: string | null;
  pendingCorrection?: PendingMaterialCorrection | null;
}

/**
 * For an OT store item the item master and the stock issued say what it is, so `brand`, `specification` and `mrp` are for
 * a consignment or patient-supplied item only (an implant needs its brand, maker and MRP). `unitPrice` may not be above
 * the pack's MRP, nor a price-controlled implant's above its NPPA ceiling.
 */
export interface AddSurgeryMaterialRequest {
  kind: MaterialKind;
  supplyItemId: string | null;
  itemName: string;
  manufacturer: string | null;
  lotNumber: string | null;
  serialNumber: string | null;
  expiryDate: string | null;
  quantity: number;
  unitPrice: number;
  brand?: string | null;
  specification?: string | null;
  mrp?: number | null;
  /** A consignment coronary stent's or knee implant's NPPA ceiling price with GST, from the hospital's price list. */
  ceilingPrice?: number | null;
}

/** A usable batch of an OT store item (quantities in the item's base unit). */
export interface OtStoreBatch {
  batchId: string;
  batchNumber: string;
  expiryDate: string | null;
  available: number;
  mrp: number;
}

/**
 * An item in stock in the facility's OT store (`GET /api/v1/ot/store-items`), the store surgery materials are issued
 * from. `available` is what can be issued now; `batches` are the first three to issue, nearest expiry first (FEFO), and
 * `mrp` is the MRP of the first. Record it with `supplyItemId = itemId`, `itemName = name` and the chosen batch's
 * `lotNumber = batchNumber` and `expiryDate`.
 */
export interface OtStoreItem {
  itemId: string;
  code: string;
  name: string;
  genericName: string | null;
  manufacturer: string | null;
  type: string;
  baseUnit: string;
  available: number;
  nearestExpiry: string | null;
  mrp: number | null;
  batches: OtStoreBatch[];
  brand?: string | null;
  specification?: string | null;
  /** The NPPA ceiling price of a unit of a price-controlled implant: a unit is charged at most the lower of it and the MRP. */
  ceilingPrice?: number | null;
}

/** Service catalogue item (masters look-up), used to pick the planned procedure. */
export interface ServiceItemDto {
  id: string;
  code: string;
  name: string;
  basePrice: number;
  isActive: boolean;
}

// ---------------------------------------------------------------- queries

export interface CalendarParams {
  date: string;
  view: 'day' | 'week';
  theatreId?: string;
  surgeonId?: string;
}

export interface UtilisationParams {
  from: string;
  to: string;
  theatreId?: string;
  minutesPerDay?: number;
}

export interface BookingFilters {
  from?: string;
  to?: string;
  status?: SurgeryStatus;
  theatreId?: string;
  search?: string;
  sort?: string;
  desc?: boolean;
  page?: number;
}

export const otKeys = {
  all: ['ot'] as const,
  theatres: (includeInactive: boolean) => ['ot', 'theatres', includeInactive] as const,
  calendars: ['ot', 'calendar'] as const,
  calendar: (params: CalendarParams) => ['ot', 'calendar', params] as const,
  utilisation: (params: UtilisationParams) => ['ot', 'utilisation', params] as const,
  bookingLists: ['ot', 'bookings'] as const,
  bookings: (filters: BookingFilters) => ['ot', 'bookings', filters] as const,
  booking: (id: string) => ['ot', 'booking', id] as const,
  anaesthesia: (id: string) => ['ot', 'booking', id, 'anaesthesia'] as const,
  operationNote: (id: string) => ['ot', 'booking', id, 'operation-note'] as const,
  recovery: (id: string) => ['ot', 'booking', id, 'recovery'] as const,
  materials: (id: string) => ['ot', 'booking', id, 'materials'] as const,
  storeItems: (search: string) => ['ot', 'store-items', search] as const,
  trace: (lot: string, serial: string) => ['ot', 'implant-trace', lot, serial] as const,
};

/** GET that treats 404 as "not written yet" (anaesthesia record, operation note). */
async function getOrNull<T>(path: string, signal: AbortSignal): Promise<T | null> {
  try {
    return await api.get<T>(path, { signal });
  } catch (error) {
    if (isApiError(error) && error.status === 404) {
      return null;
    }
    throw error;
  }
}

export const otQueries = {
  theatres: (includeInactive = false) =>
    queryOptions({
      queryKey: otKeys.theatres(includeInactive),
      queryFn: ({ signal }) => api.get<TheatreDto[]>('/api/v1/ot/theatres', { query: { includeInactive }, signal }),
      staleTime: 5 * 60_000,
    }),
  calendar: (params: CalendarParams) =>
    queryOptions({
      queryKey: otKeys.calendar(params),
      queryFn: ({ signal }) => api.get<OtCalendar>('/api/v1/ot/calendar', { query: { ...params }, signal }),
      placeholderData: keepPreviousData,
      refetchInterval: 60_000,
    }),
  utilisation: (params: UtilisationParams) =>
    queryOptions({
      queryKey: otKeys.utilisation(params),
      queryFn: ({ signal }) => api.get<OtUtilisationReport>('/api/v1/ot/utilisation', { query: { ...params }, signal }),
      placeholderData: keepPreviousData,
    }),
  bookings: (filters: BookingFilters) =>
    queryOptions({
      queryKey: otKeys.bookings(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<SurgeryListItem>>('/api/v1/ot/bookings', { query: { ...filters, pageSize: 25 }, signal }),
      placeholderData: keepPreviousData,
    }),
  booking: (id: string) =>
    queryOptions({
      queryKey: otKeys.booking(id),
      queryFn: ({ signal }) => api.get<SurgeryDetail>(`/api/v1/ot/bookings/${id}`, { signal }),
    }),
  anaesthesia: (id: string) =>
    queryOptions({
      queryKey: otKeys.anaesthesia(id),
      queryFn: ({ signal }) => getOrNull<AnaesthesiaRecordDto>(`/api/v1/ot/bookings/${id}/anaesthesia`, signal),
    }),
  operationNote: (id: string) =>
    queryOptions({
      queryKey: otKeys.operationNote(id),
      queryFn: ({ signal }) => getOrNull<OperationNoteDto>(`/api/v1/ot/bookings/${id}/operation-note`, signal),
    }),
  recovery: (id: string) =>
    queryOptions({
      queryKey: otKeys.recovery(id),
      queryFn: ({ signal }) => getOrNull<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery`, signal),
    }),
  materials: (id: string) =>
    queryOptions({
      queryKey: otKeys.materials(id),
      queryFn: ({ signal }) => api.get<SurgeryMaterialDto[]>(`/api/v1/ot/bookings/${id}/materials`, { signal }),
    }),
  /** 422 `stock.no_store` or `stock.store_ambiguous` when the facility has no single active OT store. */
  storeItems: (search: string) =>
    queryOptions({
      queryKey: otKeys.storeItems(search),
      queryFn: ({ signal }) =>
        api.get<OtStoreItem[]>('/api/v1/ot/store-items', { query: { search: search || undefined, take: 20 }, signal }),
      staleTime: 30_000,
    }),
  trace: (lot: string, serial: string) =>
    queryOptions({
      queryKey: otKeys.trace(lot, serial),
      queryFn: ({ signal }) =>
        api.get<ImplantTraceItem[]>('/api/v1/ot/implants/trace', {
          query: { lot: lot || undefined, serial: serial || undefined },
          signal,
        }),
      enabled: Boolean(lot || serial),
      staleTime: 0,
    }),
};

const phasePath: Record<SafetyPhase, string> = { SignIn: 'sign-in', TimeOut: 'time-out', SignOut: 'sign-out' };

export const otApi = {
  saveTheatre: async (id: string | null, request: SaveTheatreRequest): Promise<void> => {
    if (id) {
      await api.put<void>(`/api/v1/ot/theatres/${id}`, request);
    } else {
      await api.post<{ id: string }>('/api/v1/ot/theatres', request);
    }
  },
  createBooking: (request: CreateSurgeryBookingRequest) => api.post<SurgeryCreated>('/api/v1/ot/bookings', request),
  updatePlan: (id: string, request: UpdateSurgeryPlanRequest) => api.put<void>(`/api/v1/ot/bookings/${id}`, request),
  schedule: (id: string, request: ScheduleSurgeryRequest) =>
    api.post<void>(`/api/v1/ot/bookings/${id}/schedule`, request),
  postpone: (id: string, reason: string) => api.post<void>(`/api/v1/ot/bookings/${id}/postpone`, { reason }),
  cancel: (id: string, reason: string) => api.post<void>(`/api/v1/ot/bookings/${id}/cancel`, { reason }),
  receive: (id: string) => api.post<void>(`/api/v1/ot/bookings/${id}/receive`),
  /** `version`: the booking the ticks were made on; a checklist changed meanwhile is not written over (REL-04). */
  recordPreOp: (id: string, items: ChecklistInput[], version: number) =>
    api.put<void>(`/api/v1/ot/bookings/${id}/pre-op-checklist`, { items, version }),
  confirmSafety: (id: string, phase: SafetyPhase, items: ChecklistInput[]) =>
    api.post<void>(`/api/v1/ot/bookings/${id}/safety-checklist/${phasePath[phase]}`, { items }),
  start: (id: string) => api.post<void>(`/api/v1/ot/bookings/${id}/start`),
  /** The emergency doctrine: the operating surgeon, with the reason and the second doctor's confirmation (audited at Critical). */
  waiveConsent: (id: string, request: WaiveSurgicalConsentRequest) =>
    api.post<void>(`/api/v1/ot/bookings/${id}/consent-waiver`, request),
  complete: (id: string) => api.post<void>(`/api/v1/ot/bookings/${id}/complete`),
  retryCharges: (id: string) => api.post<ChargeOutcome>(`/api/v1/ot/bookings/${id}/charges/retry`),
  saveAnaesthesia: (id: string, request: SaveAnaesthesiaRecordRequest) =>
    api.put<AnaesthesiaRecordDto>(`/api/v1/ot/bookings/${id}/anaesthesia`, request),
  addVitals: (id: string, rows: AnaesthesiaVitals[]) =>
    api.post<AnaesthesiaRecordDto>(`/api/v1/ot/bookings/${id}/anaesthesia/vitals`, { rows }),
  saveOperationNote: (id: string, request: SaveOperationNoteRequest) =>
    api.put<OperationNoteDto>(`/api/v1/ot/bookings/${id}/operation-note`, request),
  addMaterial: (id: string, request: AddSurgeryMaterialRequest) =>
    api.post<SurgeryMaterialDto>(`/api/v1/ot/bookings/${id}/materials`, request),
  removeMaterial: (id: string, materialId: string) =>
    api.delete<void>(`/api/v1/ot/bookings/${id}/materials/${materialId}`),
  /** 202: the correction waits for the OT in-charge (`ot.materials.approve`), never the one who asked. */
  correctMaterial: (id: string, materialId: string, request: CorrectSurgeryMaterialRequest) =>
    api.post<ApprovalRequestDto>(`/api/v1/ot/bookings/${id}/materials/${materialId}/corrections`, request),
  receiveInRecovery: (id: string, request: ReceiveInRecoveryRequest) =>
    api.post<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery/receive`, request),
  /** No confirmation: the signed-in user is the anaesthetist. With one: the anaesthetist confirmed at this screen. */
  recoveryHandover: (id: string, witnessConfirmationId: string | null, notes: string | null) =>
    api.post<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery/handover`, { witnessConfirmationId, notes }),
  addRecoveryObservation: (id: string, request: AddRecoveryObservationRequest) =>
    api.post<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery/observations`, request),
  dischargeFromRecovery: (id: string, destination: RecoveryDestination) =>
    api.post<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery/discharge`, { destination }),
  /** The anaesthetist (`ot.anaesthesia.record`) sends the patient to the ward below the score, with the reason. */
  overrideRecoveryDischarge: (id: string, reason: string) =>
    api.post<RecoveryRecordDto>(`/api/v1/ot/bookings/${id}/recovery/discharge/override`, { reason }),
  recordCount: (id: string, request: RecordSurgicalCountRequest) =>
    api.post<void>(`/api/v1/ot/bookings/${id}/counts`, request),
  resolveDiscrepancy: (id: string, discrepancyId: string, request: ResolveCountDiscrepancyRequest) =>
    api.post<CountDiscrepancyResolved>(
      `/api/v1/ot/bookings/${id}/counts/discrepancies/${discrepancyId}/resolve`,
      request,
    ),
};

/** Procedures from the service catalogue (Surgery category), without the OT time/fee items. */
export async function searchProcedures(search: string): Promise<(LookupItem & { basePrice: number })[]> {
  const items = await api.get<ServiceItemDto[]>('/api/v1/masters/lookups/services', {
    query: { category: 'Surgery', search: search || undefined },
  });
  return items
    .filter((item) => !item.code.toUpperCase().startsWith('OT-'))
    .map((item) => ({ id: item.id, code: item.code, name: item.name, basePrice: item.basePrice }));
}
