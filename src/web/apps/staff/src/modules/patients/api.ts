import type {
  AadhaarCaptureSetup,
  Address,
  BloodGroup,
  Gender,
  MaritalStatus,
  PagedResult,
  PayerType,
} from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { PaperRegistration } from './downtimeApi';
import { photoDataUrl } from './photo';

export const PATIENT_CATEGORIES = [
  'General',
  'Staff',
  'StaffDependent',
  'SeniorCitizen',
  'Vip',
  'Corporate',
  'Insurance',
  'GovernmentScheme',
  'BelowPovertyLine',
  'Charity',
  'International',
] as const;
export type PatientCategory = (typeof PATIENT_CATEGORIES)[number];

export const GUARDIAN_RELATIONS = [
  'SonOf',
  'DaughterOf',
  'WifeOf',
  'HusbandOf',
  'FatherOf',
  'MotherOf',
  'Guardian',
] as const;
export type GuardianRelation = (typeof GUARDIAN_RELATIONS)[number];

export const guardianRelationLabel: Record<GuardianRelation, string> = {
  SonOf: 'S/o',
  DaughterOf: 'D/o',
  WifeOf: 'W/o',
  HusbandOf: 'H/o',
  FatherOf: 'F/o',
  MotherOf: 'M/o',
  Guardian: 'Guardian',
};

export interface PatientListItem {
  id: string;
  uhid: string;
  fullName: string;
  gender: Gender;
  dateOfBirth: string | null;
  age: string | null;
  phoneMasked: string | null;
  category: PatientCategory;
  isVip: boolean;
  isDeceased: boolean;
  registeredAt: string;
  lastVisitAt: string | null;
}

export interface PatientDetail {
  id: string;
  uhid: string;
  title: string | null;
  firstName: string;
  middleName: string | null;
  lastName: string | null;
  fullName: string;
  gender: Gender;
  dateOfBirth: string | null;
  isDateOfBirthEstimated: boolean;
  age: string | null;
  bloodGroup: BloodGroup;
  maritalStatus: MaritalStatus;
  phone: string | null;
  alternatePhone: string | null;
  email: string | null;
  address: Address;
  guardianName: string | null;
  guardianRelation: GuardianRelation | null;
  emergencyContactName: string | null;
  emergencyContactPhone: string | null;
  emergencyContactRelation: string | null;
  occupation: string | null;
  religion: string | null;
  nationality: string | null;
  preferredLanguage: string | null;
  category: PatientCategory;
  abhaNumberMasked: string | null;
  abhaAddress: string | null;
  aadhaarLast4: string | null;
  /** The full Aadhaar number is on record (encrypted); false or absent with `aadhaarLast4`: only those digits are. */
  aadhaarInFull?: boolean;
  photoFileId: string | null;
  registeredFacilityId: string;
  registeredAt: string;
  isVip: boolean;
  isDeceased: boolean;
  deceasedAt: string | null;
  mergedIntoPatientId: string | null;
  notes: string | null;
  isActive: boolean;
  version: number;
  /**
   * The phone numbers, email, street address and emergency contact's phone came masked: this role does not contact or bill
   * patients (`patients.contact.read`, SRS PRV-03), and so does not edit their details either.
   */
  contactsMasked?: boolean;
  /**
   * Changes to the record waiting for a second person (maker-checker, slice 7): an identity change, a VIP restriction
   * lifted, the deceased status set or taken back. The record shows its present values everywhere until one is approved.
   * Absent when nothing waits.
   */
  pendingChanges?: PendingPatientChange[] | null;
  /**
   * Until when the signed-in user may still correct the name, sex, date of birth, ABHA or Aadhaar at once: they
   * registered the patient within the last day and the patient has not been seen yet. Absent or null: a change to them
   * is asked for, and someone who approves identity changes decides it.
   */
  identityCorrectableUntil?: string | null;
  /**
   * When the mobile number the record has now was verified: a code at the desk (Verify mobile), a number change with a
   * code, or the patient portal (date of birth or UHID). Absent or null while it is not: the portal keeps the record from
   * whoever signs in with the number until they confirm it, and reports, prescriptions, bills and discharge summaries go
   * to the number without the document.
   */
  phoneVerifiedAt?: string | null;
}

/** A change to a patient's record waiting for a second person: the request, its kind, what it does, who asked and when. */
export interface PendingPatientChange {
  approvalId: string;
  kind: string;
  title: string;
  summary: string;
  requestedBy: string;
  requestedAt: string;
}

export interface PatientSummary {
  id: string;
  uhid: string;
  fullName: string;
  gender: Gender;
  dateOfBirth: string | null;
  age: string | null;
  phone: string | null;
  bloodGroup: BloodGroup;
  category: PatientCategory;
  isVip: boolean;
  isDeceased: boolean;
  photoFileId: string | null;
}

/** Fields shared by registration and update (the server validates everything again). */
export interface PatientFormPayload {
  title: string | null;
  firstName: string;
  middleName: string | null;
  lastName: string | null;
  gender: Gender;
  dateOfBirth: string | null;
  ageYears: number | null;
  ageMonths: number | null;
  phone: string | null;
  alternatePhone: string | null;
  email: string | null;
  address: Address | null;
  bloodGroup: BloodGroup | null;
  maritalStatus: MaritalStatus | null;
  guardianName: string | null;
  guardianRelation: GuardianRelation | null;
  emergencyContactName: string | null;
  emergencyContactPhone: string | null;
  emergencyContactRelation: string | null;
  occupation: string | null;
  religion: string | null;
  nationality: string | null;
  preferredLanguage: string | null;
  category: PatientCategory | null;
  abhaNumber: string | null;
  abhaAddress: string | null;
  aadhaarNumber: string | null;
  /** The patient, told why it is asked for and that it is their choice, agreed to give the number: needed with one. */
  aadhaarConsent?: boolean;
  photoFileId: string | null;
  isVip: boolean;
  notes: string | null;
}

export interface RegisterPatientRequest extends PatientFormPayload {
  /** The desk looked at the likely duplicates the server found (409 `patient.possible_duplicate`): somebody else. */
  confirmedNotDuplicate: boolean;
  /**
   * Why the patient is not the person in the records shown, at least 10 characters (kept in the audit trail): the server
   * answers 400 on `notDuplicateReason` without one when it finds a strong match.
   */
  notDuplicateReason?: string | null;
  /** The records the desk was shown; one registered since is shown again (409) rather than confirmed unseen. */
  notDuplicateOf?: string[] | null;
  /** The patient agreed at the desk to get reminders and updates on WhatsApp on `phone` (INT-WA). */
  whatsAppOptIn?: boolean;
  /** The desk gave the patient the privacy notice (DPDP s.5); recorded with the notice's current version. */
  privacyNoticeGiven?: boolean;
  /** Entered from the paper form filled in while HC360 was down, under the downtime UHID written on it. */
  paper?: PaperRegistration | null;
}

export interface UpdatePatientRequest extends PatientFormPayload {
  isDeceased: boolean;
  deceasedAt: string | null;
  isActive: boolean;
  version: number;
  /**
   * `photoFileId` null keeps the patient's photo (the server never clears it because a save left it out); `removePhoto`
   * takes it away. See `photoChange`.
   */
  removePhoto: boolean;
  /**
   * Why, when the save asks a second person for something (an identity change after the correction window, a VIP
   * restriction lifted, the deceased status): the server answers 400 on `changeReason` without one.
   */
  changeReason?: string | null;
}

export interface DuplicateCandidate {
  id: string;
  uhid: string;
  fullName: string;
  gender: Gender;
  age: string | null;
  phoneMasked: string | null;
  score: number;
  reason: string;
}

export interface DuplicateCheckRequest {
  firstName: string | null;
  lastName: string | null;
  dateOfBirth: string | null;
  phone: string | null;
  abhaNumber: string | null;
  aadhaarNumber: string | null;
}

export type VisitType = 'OutPatient' | 'InPatient' | 'Emergency' | 'DayCare' | 'Telehealth' | 'HealthCheckup';
export type VisitStatus = 'Open' | 'InProgress' | 'Completed' | 'Cancelled';
export type TokenStatus = 'Waiting' | 'Called' | 'InService' | 'Completed' | 'Skipped' | 'NoShow' | 'Cancelled';
export type TokenPriority = 'Normal' | 'Priority' | 'Emergency';
/** How an out-patient came (SRS OPW-01): checked in from an appointment, or registered by the front desk as a walk-in. */
export type VisitOrigin = 'Appointment' | 'WalkIn';
export type ReferralSource =
  'Self' | 'Doctor' | 'Hospital' | 'HealthCamp' | 'Online' | 'Corporate' | 'Advertisement' | 'Other';

/**
 * The patient's payer for the banner (`GET /api/v1/patients/{id}/payer`, UX-04), chosen by the server: the open visit's,
 * else the last visit's that was not cancelled (`isCurrentVisit: false`). The name, masked policy number and policy end
 * date come only to staff who may read payers and policies, for a payer other than self-pay.
 */
export interface PatientPayer {
  visitId: string;
  isCurrentVisit: boolean;
  payerType: PayerType;
  payerId: string | null;
  payerName: string | null;
  policyNumber: string | null;
  validUntil: string | null;
}

export interface VisitListItem {
  id: string;
  visitNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  gender: Gender;
  age: string | null;
  type: VisitType;
  status: VisitStatus;
  departmentId: string | null;
  departmentName: string | null;
  practitionerId: string | null;
  practitionerName: string | null;
  visitedAt: string;
  completedAt: string | null;
  isFollowUp: boolean;
  isFreeFollowUp: boolean;
  payerType: PayerType;
  isMlc: boolean;
  tokenLabel: string | null;
  tokenStatus: TokenStatus | null;
}

export interface QueueTokenDto {
  id: string;
  visitId: string;
  patientId: string;
  departmentId: string;
  practitionerId: string | null;
  tokenDate: string;
  sequence: number;
  label: string;
  status: TokenStatus;
  priority: TokenPriority;
  issuedAt: string;
  calledAt: string | null;
  serviceStartedAt: string | null;
  completedAt: string | null;
  room: string | null;
  callCount: number;
}

export interface VisitDetail {
  id: string;
  visitNumber: string;
  patientId: string;
  type: VisitType;
  status: VisitStatus;
  departmentId: string | null;
  practitionerId: string | null;
  appointmentId: string | null;
  visitedAt: string;
  completedAt: string | null;
  isFollowUp: boolean;
  isFreeFollowUp: boolean;
  previousVisitId: string | null;
  payerType: PayerType;
  payerId: string | null;
  referralSource: ReferralSource;
  referredBy: string | null;
  chiefComplaint: string | null;
  isMlc: boolean;
  mlcNumber: string | null;
  notes: string | null;
  cancelReason: string | null;
  token: QueueTokenDto | null;
  version: number;
  /** Null for a visit from before visits said how the patient came, and for other visit types. */
  origin?: VisitOrigin | null;
}

export interface CreateVisitRequest {
  patientId: string;
  type: VisitType;
  departmentId: string | null;
  practitionerId: string | null;
  appointmentId: string | null;
  payerType: PayerType;
  payerId: string | null;
  referralSource: ReferralSource;
  referredBy: string | null;
  chiefComplaint: string | null;
  isMlc: boolean;
  mlcNumber: string | null;
  notes: string | null;
  priority: TokenPriority;
  issueToken: boolean;
  notifyPatient: boolean;
  /**
   * Required for an out-patient visit with no appointment where the out-patient steps are mandatory (400 on `origin`);
   * a visit checked in from its appointment is `Appointment` whatever is sent.
   */
  origin?: VisitOrigin | null;
}

export const CONSENT_TYPES = [
  'GeneralTreatment',
  'DataSharing',
  'Telehealth',
  'Research',
  'SmsWhatsAppUpdates',
  'MarketingCommunication',
  'Photography',
  'HighRiskProcedure',
  'Anaesthesia',
  'BloodTransfusion',
  'PrivacyNotice',
] as const;
export type ConsentType = (typeof CONSENT_TYPES)[number];

/** A recorded consent (EHR-06), newest first. A withdrawn consent stays as history. */
export interface ConsentDto {
  id: string;
  type: ConsentType;
  consentVersion: string;
  granted: boolean;
  capturedAt: string;
  /** Null when no staff member recorded it (for example a reply on WhatsApp). */
  capturedByName: string | null;
  witnessName: string | null;
  signedByRelation: string | null;
  signedByName: string | null;
  documentFileId: string | null;
  revokedAt: string | null;
  revokedReason: string | null;
  /** Null when no staff member withdrew it (for example a STOP reply on WhatsApp). */
  revokedByName: string | null;
  notes: string | null;
  /** Given and not withdrawn. */
  isActive: boolean;
  /** A record-sharing consent limited to some accounts, purposes, records or dates; null shares the whole record. */
  sharingScope?: RecordSharingScopeDto | null;
}

/** Why another provider reads the record: the HL7 v3 purposes of use, as the server names them. */
export const SHARING_PURPOSES = [
  'Treatment',
  'EmergencyTreatment',
  'CareManagement',
  'Payment',
  'PublicHealth',
  'Research',
  'PatientRequest',
] as const;
export type SharingPurpose = (typeof SHARING_PURPOSES)[number];

/**
 * The kinds of records a record-sharing consent can name. Counselling notes are shared only when a consent names them
 * (`NAMED_ONLY_RECORD_KINDS`); a consent that names no kinds shares every other kind.
 */
export const SHARED_RECORD_KINDS = [
  'Visits',
  'Allergies',
  'Medicines',
  'LabResults',
  'ScansAndHeartTests',
  'VitalSigns',
  'Documents',
  'Immunisations',
  'ClinicalNotes',
  'CounsellingNotes',
  'Procedures',
] as const;
export type SharedRecordKind = (typeof SHARED_RECORD_KINDS)[number];

/** Kinds a consent shares only when it names them (the server's `SharedRecordKinds.NamedOnly`). */
export const NAMED_ONLY_RECORD_KINDS: readonly SharedRecordKind[] = ['CounsellingNotes'];

/** An account another care provider reads records with through the FHIR API. */
export interface SharingPartner {
  id: string;
  name: string;
}

/** What a record-sharing consent covers; an empty or null list, or a null date, leaves that part open. */
export interface RecordSharingScope {
  shareWith: string[] | null;
  purposes: SharingPurpose[] | null;
  kinds: SharedRecordKind[] | null;
  /** yyyy-MM-dd, hospital dates. */
  recordsFrom: string | null;
  recordsTo: string | null;
  /** The last day the consent lets anyone read. */
  until: string | null;
}

/** A record-sharing consent's scope as shown, the accounts by name. */
export interface RecordSharingScopeDto {
  shareWith: SharingPartner[];
  purposes: SharingPurpose[];
  kinds: SharedRecordKind[];
  recordsFrom: string | null;
  recordsTo: string | null;
  until: string | null;
}

export interface CaptureConsentRequest {
  type: ConsentType;
  /** At most 16 characters; the server records "1.0" when it is null. */
  consentVersion: string | null;
  granted: boolean;
  witnessName: string | null;
  signedByRelation: string | null;
  /** Required when `signedByRelation` is given. */
  signedByName: string | null;
  documentFileId: string | null;
  notes: string | null;
  /** Only for a given record-sharing consent; null shares the whole record with every partner account. */
  sharingScope?: RecordSharingScope | null;
  /**
   * The whole record shared with no signed form: the confirmation of the witness, another member of staff who confirmed at
   * this screen (`POST /api/v1/auth/witness`, purpose `consent.record_sharing`). Without it the server answers 422
   * `consent.witness_required` (MAKER-CHECKER.md, slice 14).
   */
  witnessConfirmationId?: string | null;
}

/** Where a WhatsApp opt-in was given. */
export type WhatsAppOptInSource = 'RegistrationDesk' | 'Portal' | 'WhatsAppStart';

/**
 * The WhatsApp choices of the patient's mobile number (INT-WA). They belong to the number, so family members registered
 * with it share them. Reminders and campaigns go on WhatsApp only when `reachable`; bills, reports and other messages
 * about the patient's care go unless `optedOut`.
 */
export interface WhatsAppConsentDto {
  /** Masked; null when the patient has no mobile number. */
  phone: string | null;
  optedIn: boolean;
  optedInAt: string | null;
  source: WhatsAppOptInSource | null;
  /** Who recorded the latest opt-in; null for a START reply. */
  capturedByName: string | null;
  /** A STOP reply (or the portal's "off") is in force. */
  optedOut: boolean;
  optedOutAt: string | null;
  reachable: boolean;
}

/** What the patient is to the family member who sees their records in the portal (PP-01). */
export const FAMILY_RELATIONS = ['Parent', 'Child', 'Spouse', 'Sibling', 'Grandparent', 'Grandchild', 'Other'] as const;
export type FamilyRelation = (typeof FAMILY_RELATIONS)[number];

/** Made by staff at the front desk, or in the portal with a code sent to the patient's own number. */
export type FamilyLinkSource = 'FrontDesk' | 'PortalCode';

/** A family member's portal account that sees the patient's records. An ended link stays as history. */
export interface PortalFamilyLinkDto {
  id: string;
  /** The number (E.164) the family member signs in to the portal with. */
  accountPhone: string;
  relation: FamilyRelation;
  source: FamilyLinkSource;
  linkedAt: string;
  linkedByName: string | null;
  /** Front desk: who agreed, the patient or their guardian. */
  consentGivenBy: string | null;
  /** The patient's number the code went to (read out at the desk, or passed on in the portal). */
  codeSentTo: string | null;
  revokedAt: string | null;
  revokedByName: string | null;
  revokedReason: string | null;
  isActive: boolean;
}

/** Who sees the patient's records in the portal: anyone signed in with the patient's own number, and the links. */
export interface PatientPortalAccessDto {
  ownPhone: string | null;
  links: PortalFamilyLinkDto[];
}

export interface LinkFamilyMemberRequest {
  accountPhone: string;
  relation: FamilyRelation;
  consentGivenBy: string;
  identityChecked: boolean;
}

/** The channels a link to the patient portal goes on (PP-01). */
export const PORTAL_LINK_CHANNELS = ['Sms', 'WhatsApp'] as const;
export type PortalLinkChannel = (typeof PORTAL_LINK_CHANNELS)[number];

/** Opened: a sign-in code was asked for through it; it keeps working until it expires. */
export type PortalLinkState = 'Active' | 'Opened' | 'Expired' | 'Revoked';

/** A link to the portal sent to the patient's registered number. Neither the link nor its token is ever shown. */
export interface PortalLinkDto {
  id: string;
  sentAt: string;
  sentByName: string | null;
  channels: PortalLinkChannel[];
  /** The number it went to, masked (+91******3210). */
  maskedPhone: string;
  expiresAt: string;
  openedAt: string | null;
  state: PortalLinkState;
  revokedAt: string | null;
  /** `replaced` (a newer link was sent) or `number_changed` (the patient's number changed). */
  revokedReason: string | null;
}

/** Why no link can be sent now, by code (`portal.link_desk_only`, `portal.link_no_mobile`…) and in words. */
export interface PortalLinkRefusal {
  code: string;
  message: string;
}

/** The latest links sent to the patient (5 at most), and what a new one would go to. */
export interface PatientPortalLinksDto {
  /** The patient's number, masked; null without one. */
  maskedPhone: string | null;
  /** For staff who may send links: why none can be sent now; null when one can. */
  cannotSend: PortalLinkRefusal | null;
  /** The number replied STOP on WhatsApp: a link goes by SMS only. */
  whatsAppStopped: boolean;
  links: PortalLinkDto[];
}

/** The link sent: SMS only when WhatsApp was stopped for the number, which `notice` then says. */
export interface PortalLinkSent {
  id: string;
  channels: PortalLinkChannel[];
  expiresAt: string;
  maskedPhone: string;
  notice: string | null;
}

export const PATIENT_DOCUMENT_TYPES = [
  'IdProof',
  'InsuranceCard',
  'ExternalReport',
  'ReferralLetter',
  'Consent',
  'Prescription',
  'DischargeSummary',
  'Imaging',
  'Photo',
  'Other',
] as const;
export type PatientDocumentType = (typeof PATIENT_DOCUMENT_TYPES)[number];

/** A document attached to the patient record (EHR-04), newest first. */
export interface PatientDocumentDto {
  id: string;
  fileId: string;
  type: PatientDocumentType;
  title: string;
  /** The date on the document ("yyyy-MM-dd"), not when it was attached (`createdAt`). */
  documentDate: string | null;
  /** Where the document came from, such as an outside lab or hospital. */
  source: string | null;
  notes: string | null;
  createdAt: string;
  fileName: string | null;
  contentType: string | null;
  sizeBytes: number | null;
}

/** Attaches a file already uploaded to the file store (`POST /api/v1/files`). */
export interface AttachDocumentRequest {
  fileId: string;
  type: PatientDocumentType;
  /** Required; at most 200 characters. */
  title: string;
  /** Not after today in the hospital (IST). */
  documentDate: string | null;
  /** At most 200 characters. */
  source: string | null;
  notes: string | null;
}

/** Why the two records are the same person: 10 to 500 characters, kept in the audit trail. */
export const MERGE_REASON_LIMITS = { min: 10, max: 500 } as const;

/** Why a likely duplicate is somebody else (`notDuplicateReason`): 10 to 500 characters, kept in the audit trail. */
export const NOT_DUPLICATE_REASON_LIMITS = { min: 10, max: 500 } as const;

export interface MergePatientRequest {
  intoPatientId: string;
  reason: string;
}

export interface PatientSearchParams {
  search?: string;
  page?: number;
  pageSize?: number;
  sort?: string;
  desc?: boolean;
  gender?: Gender;
  category?: PatientCategory;
}

export type IdentityCheckOutcome = 'Verified' | 'NotVerified' | 'Failed';

/**
 * A check of the patient's identity with their Aadhaar fingerprint (INT-BIO), as UIDAI answered it. The number itself is
 * never kept: only its last 4 digits, and whether a Virtual ID was used.
 */
export interface IdentityCheckDto {
  id: string;
  method: 'AadhaarFingerprint';
  outcome: IdentityCheckOutcome;
  message: string;
  aadhaarLast4: string;
  usedVirtualId: boolean;
  /** The check linked the Aadhaar number to a record that had none. */
  linkedAadhaar: boolean;
  /** `uidai`, or `simulator` for training. */
  provider: string;
  /** UIDAI's error code when the fingerprint did not match or could not be checked. */
  errorCode: string | null;
  /** HC360's transaction id, which UIDAI's answer repeats. */
  transactionId: string | null;
  /** UIDAI's response code: its reference for the check. */
  responseCode: string | null;
  deviceProviderId: string | null;
  deviceModelId: string | null;
  checkedAt: string;
  checkedByName: string | null;
}

export interface VerifyIdentityRequest {
  /** The 12-digit Aadhaar number or the 16-digit Virtual ID, as the patient gives it. */
  aadhaarNumber: string;
  /** The capture as the fingerprint reader encrypted it (`PidData`). */
  pidData: string;
  /** The patient agreed to Aadhaar authentication. */
  consent: boolean;
}

/** Confidential kinds of record (gap R-4, server `SensitiveCategory`). */
export const SENSITIVE_CATEGORIES = ['Hiv', 'MentalHealth', 'Mtp', 'SexualViolence'] as const;
export type SensitiveCategory = (typeof SENSITIVE_CATEGORIES)[number];

export interface SensitiveCategoriesDto {
  categories: SensitiveCategory[];
  version: number;
  /** Categories asked to be taken out: still in force until another doctor who manages them approves (slice 7). */
  waitingRemoval?: SensitiveCategory[] | null;
  /** That request: who asked and when. */
  waiting?: PendingPatientChange | null;
}

export const patientKeys = {
  all: ['patients'] as const,
  search: (params: PatientSearchParams) => ['patients', 'search', params] as const,
  detail: (id: string) => ['patients', 'detail', id] as const,
  visits: (id: string, page: number) => ['patients', 'visits', id, page] as const,
  visit: (visitId: string) => ['patients', 'visit', visitId] as const,
  /** Under the patient's visits, so whatever refreshes the visits refreshes the banner's payer too. */
  payer: (id: string) => ['patients', 'visits', id, 'payer'] as const,
  consents: (id: string) => ['patients', 'consents', id] as const,
  sharingPartners: () => ['patients', 'sharing-partners'] as const,
  whatsApp: (id: string) => ['patients', 'whatsapp', id] as const,
  portalFamily: (id: string) => ['patients', 'portal-family', id] as const,
  portalLinks: (id: string) => ['patients', 'portal-links', id] as const,
  documents: (id: string) => ['patients', 'documents', id] as const,
  photo: (fileId: string) => ['patients', 'photo', fileId] as const,
  identityChecks: (id: string) => ['patients', 'identity-checks', id] as const,
  identitySetup: ['patients', 'identity-setup'] as const,
  sensitive: (id: string) => ['patients', 'sensitive', id] as const,
  phoneChange: (id: string) => ['patients', 'phone-change', id] as const,
  phoneVerification: (id: string) => ['patients', 'phone-verification', id] as const,
};

export const patientQueries = {
  /** The sensitive categories of the record (needs `patients.sensitive.manage` and access to the chart). */
  sensitive: (id: string) =>
    queryOptions({
      queryKey: patientKeys.sensitive(id),
      queryFn: ({ signal }) =>
        api.get<SensitiveCategoriesDto>(`/api/v1/patients/${id}/sensitive-categories`, { signal }),
    }),
  search: (params: PatientSearchParams) =>
    queryOptions({
      queryKey: patientKeys.search(params),
      queryFn: ({ signal }) =>
        api.get<PagedResult<PatientListItem>>('/api/v1/patients', { query: { ...params }, signal }),
      placeholderData: keepPreviousData,
    }),
  detail: (id: string) =>
    queryOptions({
      queryKey: patientKeys.detail(id),
      queryFn: ({ signal }) => api.get<PatientDetail>(`/api/v1/patients/${id}`, { signal }),
    }),
  visits: (id: string, page = 1) =>
    queryOptions({
      queryKey: patientKeys.visits(id, page),
      queryFn: ({ signal }) =>
        api.get<PagedResult<VisitListItem>>(`/api/v1/patients/${id}/visits`, { query: { page, pageSize: 10 }, signal }),
      placeholderData: keepPreviousData,
    }),
  payer: (id: string) =>
    queryOptions({
      queryKey: patientKeys.payer(id),
      queryFn: ({ signal }) => api.get<{ current: PatientPayer | null }>(`/api/v1/patients/${id}/payer`, { signal }),
    }),
  visit: (visitId: string) =>
    queryOptions({
      queryKey: patientKeys.visit(visitId),
      queryFn: ({ signal }) => api.get<VisitDetail>(`/api/v1/visits/${visitId}`, { signal }),
    }),
  consents: (id: string) =>
    queryOptions({
      queryKey: patientKeys.consents(id),
      queryFn: ({ signal }) => api.get<ConsentDto[]>(`/api/v1/patients/${id}/consents`, { signal }),
    }),
  /** The accounts a record-sharing consent can name: other care providers' FHIR integration accounts. */
  sharingPartners: () =>
    queryOptions({
      queryKey: patientKeys.sharingPartners(),
      queryFn: ({ signal }) => api.get<SharingPartner[]>('/api/v1/patients/consents/sharing-partners', { signal }),
      staleTime: 5 * 60_000,
    }),
  whatsApp: (id: string) =>
    queryOptions({
      queryKey: patientKeys.whatsApp(id),
      queryFn: ({ signal }) => api.get<WhatsAppConsentDto>(`/api/v1/patients/${id}/whatsapp`, { signal }),
    }),
  portalFamily: (id: string) =>
    queryOptions({
      queryKey: patientKeys.portalFamily(id),
      queryFn: ({ signal }) => api.get<PatientPortalAccessDto>(`/api/v1/patients/${id}/portal-family`, { signal }),
    }),
  /** The links to the portal sent to the patient's number (needs `patients.read`). */
  portalLinks: (id: string) =>
    queryOptions({
      queryKey: patientKeys.portalLinks(id),
      queryFn: ({ signal }) => api.get<PatientPortalLinksDto>(`/api/v1/patients/${id}/portal-links`, { signal }),
    }),
  documents: (id: string) =>
    queryOptions({
      queryKey: patientKeys.documents(id),
      queryFn: ({ signal }) => api.get<PatientDocumentDto[]>(`/api/v1/patients/${id}/documents`, { signal }),
    }),
  identityChecks: (id: string) =>
    queryOptions({
      queryKey: patientKeys.identityChecks(id),
      queryFn: ({ signal }) => api.get<IdentityCheckDto[]>(`/api/v1/patients/${id}/identity-checks`, { signal }),
    }),
  /** What the workstation should capture, or why identity cannot be checked here (needs `patients.identity.verify`). */
  identitySetup: () =>
    queryOptions({
      queryKey: patientKeys.identitySetup,
      queryFn: ({ signal }) => api.get<AadhaarCaptureSetup>('/api/v1/patients/identity-checks/setup', { signal }),
      staleTime: 60_000,
    }),
  /** A stored photo as an image source, or null when it cannot be read. A photo file never changes, so it is kept. */
  photo: (fileId: string) =>
    queryOptions({
      queryKey: patientKeys.photo(fileId),
      queryFn: () => photoDataUrl(fileId),
      staleTime: Infinity,
      gcTime: 30 * 60_000,
      retry: false,
    }),
};

export const patientApi = {
  register: (request: RegisterPatientRequest) => api.post<{ id: string; uhid: string }>('/api/v1/patients', request),
  /**
   * Saves the details: 204 (nothing back) when all is saved; 202 with the request when something waits for a second
   * person (the rest is saved): an identity change past the correction window, a VIP restriction lifted, the deceased
   * status. 409 `approval.already_requested` while another change of that kind waits.
   */
  update: (id: string, request: UpdatePatientRequest) =>
    api.put<ApprovalRequestDto | null | undefined>(`/api/v1/patients/${id}`, request),
  duplicates: (request: DuplicateCheckRequest, signal?: AbortSignal) =>
    api.post<DuplicateCandidate[]>('/api/v1/patients/duplicates', request, { signal }),
  /**
   * Merges the duplicate `id` into the surviving record `intoPatientId` (needs `patients.merge`): its visits, tokens,
   * consents, documents and identity checks move there, and it stays only as a pointer to it. It cannot be undone. The
   * server answers 422 `patient.merge_self` for the same record and `patient.already_merged` when either one has been
   * merged; the reason (10 to 500 characters) goes into the audit trail.
   */
  /** Asks for the merge (202): another person who may merge records approves it from the approvals inbox. */
  requestMerge: (id: string, request: MergePatientRequest) =>
    api.post<ApprovalRequestDto>(`/api/v1/patients/${id}/merge`, request),
  breakGlass: (id: string, reason: string) =>
    api.post<{ patientId: string; expiresAt: string }>(`/api/v1/patients/${id}/break-glass`, { reason }),
  createVisit: (request: CreateVisitRequest) => api.post<VisitDetail>('/api/v1/visits', request),
  /**
   * Puts the record in exactly these categories, with the reason kept in the audit trail. A category added applies at
   * once (the categories back); one taken out waits for another doctor who manages them (202, the request back).
   */
  setSensitive: (id: string, categories: SensitiveCategory[], reason: string, version: number) =>
    api.put<SensitiveCategoriesDto | ApprovalRequestDto>(`/api/v1/patients/${id}/sensitive-categories`, {
      categories,
      reason,
      version,
    }),
};

/** Recording and withdrawing consents needs `patients.consents`; a restricted record answers 403 `patient.restricted`. */
export const consentApi = {
  capture: (patientId: string, request: CaptureConsentRequest) =>
    api.post<{ id: string }>(`/api/v1/patients/${patientId}/consents`, request),
  /** 422 `consent.revoked` when it is already withdrawn, `consent.not_granted` for a refusal. */
  revoke: (consentId: string, reason: string) =>
    api.post<void>(`/api/v1/patients/consents/${consentId}/revoke`, { reason }),
  /** Records that the patient told the desk they want WhatsApp messages; 422 `patient.no_mobile` without a number. */
  whatsAppOptIn: (patientId: string) => api.post<WhatsAppConsentDto>(`/api/v1/patients/${patientId}/whatsapp/opt-in`),
};

/**
 * Attaching a document needs `files.write` to upload the file and `patients.documents` to attach it; a restricted
 * record answers 403 `patient.restricted`.
 */
export const documentApi = {
  /** Stores the file encrypted, for this patient; the server checks what it is from its content, and takes up to 25 MB. */
  upload: (patientId: string, file: File) => {
    const data = new FormData();
    data.append('file', file);
    data.append('category', 'patient-document');
    data.append('patientId', patientId);
    return api.post<{ id: string }>('/api/v1/files', data, { timeoutMs: 120_000 });
  },
  attach: (patientId: string, request: AttachDocumentRequest) =>
    api.post<{ id: string }>(`/api/v1/patients/${patientId}/documents`, request),
  /** Takes the document off the record (needs `patients.documents`); 404 when it is already gone. */
  remove: (documentId: string) => api.delete<void>(`/api/v1/patients/documents/${documentId}`),
};

/**
 * One code went to the patient's own number (`sentTo`, masked) and one to the family member's (`memberSentTo`, masked);
 * nothing is shared until both are entered.
 */
export interface FamilyDeskCodeSent {
  codeId: string;
  sentTo: string;
  expiresAt: string;
  memberSentTo: string;
}

/**
 * Sharing the patient's records with a family member's portal account needs `patients.consents`, a code sent by SMS to
 * the patient's own registered number that the desk enters as the patient reads it out (MAKER-CHECKER.md, slice 14), and
 * a code sent to the family member's number that the desk enters as they read it out, which proves the number typed is
 * theirs: no link exists until both come back. Sending answers 422 `portal.family_same_number` for the patient's own
 * number, `portal.family_no_patient_phone` when the patient has no mobile number, `portal.family_code_throttled` after
 * several codes, and 409 `portal.family_already_linked`. Confirming answers 400 for a wrong code (five tries for the
 * pair; the wrong one is named, `code` or `memberCode`), 422 `portal.family_code_expired`, and 409
 * `portal.family_number_changed` when the patient's number changed since. Ending answers 422 `portal.family_link_ended`
 * when it has already ended.
 */
export const portalFamilyApi = {
  sendCode: (patientId: string, request: LinkFamilyMemberRequest) =>
    api.post<FamilyDeskCodeSent>(`/api/v1/patients/${patientId}/portal-family`, request),
  confirm: (patientId: string, codeId: string, code: string, memberCode: string, consentGivenBy: string) =>
    api.post<{ id: string }>(`/api/v1/patients/${patientId}/portal-family/codes/${codeId}/confirm`, {
      code,
      memberCode,
      consentGivenBy,
    }),
  revoke: (linkId: string, reason: string) =>
    api.post<void>(`/api/v1/patients/portal-family/${linkId}/revoke`, { reason }),
};

/**
 * Sending a link to the patient portal to the patient's registered number needs `patients.register`. A new link replaces
 * the one sent before. The server answers 422 with `portal.link_no_address` (the portal is off or has no public
 * address), `portal.link_inactive`, `portal.link_no_mobile`, `portal.link_desk_only` (portal access is given at the
 * desk; it names no reason), `portal.link_whatsapp_stopped` (WhatsApp alone, to a number that replied STOP) and
 * `portal.link_throttled` (3 links in 24 hours).
 */
export const portalLinkApi = {
  send: (patientId: string, channels: PortalLinkChannel[]) =>
    api.post<PortalLinkSent>(`/api/v1/patients/${patientId}/portal-link`, { channels }),
};

/** A change of the patient's mobile number waiting for its code: the new number masked, the code's expiry and tries left. */
export interface PhoneChange {
  changeId: string;
  maskedPhone: string;
  expiresAt: string;
  attemptsLeft: number;
}

/** The number changed, and what followed: family members' records moved with it, the old number's portal signed out. */
export interface PhoneChangeConfirmed {
  maskedPhone: string;
  familyLinksMoved: number;
  oldNumberSignedOut: boolean;
}

/**
 * Changing the patient's registered mobile number (needs `patients.register` and `patients.contact.read`, as editing
 * does): a 6-digit code goes by SMS to the new number, and the number changes when the code the patient reads out is
 * entered. Sending answers 202 with the change; 400 on `phone` for a number that is not an Indian mobile number or that
 * the record has already, 422 `patient.phone_code_throttled` with `data.retryAfterSeconds` after 3 codes to the number
 * in 15 minutes. Confirming answers 400 on `code` with `data.attemptsLeft` for a wrong code, 422
 * `patient.phone_code_expired` once it cannot be used, and 409 `patient.phone_changed_meanwhile` when the record's
 * number changed after the code was sent. `pending` is null (204) when nothing waits for a code.
 */
export const phoneChangeApi = {
  pending: async (patientId: string, signal?: AbortSignal) =>
    (await api.get<PhoneChange | undefined>(`/api/v1/patients/${patientId}/phone-change`, { signal })) ?? null,
  request: (patientId: string, phone: string) =>
    api.post<PhoneChange>(`/api/v1/patients/${patientId}/phone-change`, { phone }),
  confirm: (patientId: string, changeId: string, code: string) =>
    api.post<PhoneChangeConfirmed>(`/api/v1/patients/${patientId}/phone-change/${changeId}/confirm`, { code }),
};

/** A verification of the patient's mobile number waiting for its code: the number masked, the code's expiry and tries left. */
export interface PhoneVerification {
  verificationId: string;
  maskedPhone: string;
  expiresAt: string;
  attemptsLeft: number;
}

/** The number is verified: masked, and when. */
export interface PhoneVerified {
  maskedPhone: string;
  verifiedAt: string;
}

/**
 * Verifying the patient's registered mobile number at the desk (needs `patients.register` and `patients.contact.read`,
 * as a number change does): a 6-digit code goes to the number, and it is verified when the code the patient reads out is
 * entered. Sending answers 202 with the verification; 422 `patient.phone_already_verified`, `patient.no_mobile`, or
 * `patient.phone_code_throttled` with `data.retryAfterSeconds` (a number gets three codes in 15 minutes, changes and
 * verifications together). Confirming answers as a number change's code does: 400 on `code` with `data.attemptsLeft`,
 * 422 `patient.phone_code_expired`, 409 `patient.phone_changed_meanwhile`, 404 `patient.phone_verification_not_found`.
 * `pending` is null (204) when nothing waits for a code.
 */
export const phoneVerificationApi = {
  pending: async (patientId: string, signal?: AbortSignal) =>
    (await api.get<PhoneVerification | undefined>(`/api/v1/patients/${patientId}/phone-verification`, { signal })) ??
    null,
  request: (patientId: string) => api.post<PhoneVerification>(`/api/v1/patients/${patientId}/phone-verification`),
  confirm: (patientId: string, verificationId: string, code: string) =>
    api.post<PhoneVerified>(`/api/v1/patients/${patientId}/phone-verification/${verificationId}/confirm`, { code }),
};

/**
 * Checking the patient's identity with their Aadhaar fingerprint needs `patients.identity.verify`. The server answers
 * 422 `patient.aadhaar_mismatch` for another number than the record's, 409 `patient.aadhaar_in_use` for a number linked
 * to another patient, and 422 `patient.identity_check_failed` when UIDAI was not asked (not set up, an unusable capture).
 */
export const identityCheckApi = {
  verify: (patientId: string, request: VerifyIdentityRequest) =>
    api.post<IdentityCheckDto>(`/api/v1/patients/${patientId}/identity-checks`, request),
};
