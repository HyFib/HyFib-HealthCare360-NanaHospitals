# Merge decisions for module owners to confirm

**What this sheet is for.** The code review of 4 December 2026 (`docs/reviews/CODE-REVIEW-2026-12-04.md`, section "Still open after the fixes") asks module owners to confirm the merge decisions. Its words: "Merge decisions to confirm." and "The keep reasons in each module's `*PatientMergeMap.cs` (166 columns) are worth a review by the module owners."

When two patient records are merged, every database column that names a patient has a declared decision in the module's `*PatientMergeMap.cs`: **Moved** (the column moves to the record kept) or **Kept** (the column stays on the duplicate, with a reason). This sheet lists those declarations, module by module.

**How to use it.** For each row in your module's table, check that the decision and reason are right, then tick the OK? column. Initial and date your module's sign-off line at the end of the section. Return the whole sheet to HyFib.

Generated from the source on 9 December 2026 at commit `86afd995`.

Rows marked Moved have no reason in the source, because a `Moves` declaration takes none. The handler named in each Moved row is the one that performs the move.

## Summary

| Module | Columns moved | Columns kept | Total |
|---|---:|---:|---:|
| AI | 0 | 1 | 1 |
| Billing | 19 | 0 | 19 |
| Clinical | 29 | 0 | 29 |
| Diagnostics | 0 | 11 | 11 |
| Engagement | 7 | 0 | 7 |
| Inpatient | 15 | 0 | 15 |
| Interop | 0 | 13 | 13 |
| Patients | 11 | 5 | 16 |
| Pharmacy | 9 | 0 | 9 |
| Platform | 0 | 6 | 6 |
| Privacy | 4 | 2 | 6 |
| Quality | 4 | 0 | 4 |
| Scheduling | 2 | 0 | 2 |
| SpecialtyCare | 20 | 0 | 20 |
| SupportServices | 6 | 0 | 6 |
| Tasks | 1 | 0 | 1 |
| VirtualCare | 5 | 0 | 5 |
| **Grand total** | **132** | **38** | **170** |

The Platform section covers the platform's own map (`HyFib.HealthCare360.Platform`), which is not a module but declares patient columns in the same way.

---

## Module: AI

Source: `src/server/Modules/HyFib.HealthCare360.Modules.AI/Services/AIPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| AiUsage | PatientId | Kept | A log of what an AI call cost and for whom, kept as it was made. | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Billing

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Billing/Services/BillingPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| Bill | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Charge | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ChargeRefusal | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| CreditNote | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DebitNote | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DiscountApproval | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DoctorFeeAccrual | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| GatewayOrder | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| InsuranceClaim | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| IpAccount | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PatientAdvance | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PatientPolicy | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PaymentDispute | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PosTransaction | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PreAuthorization | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Receipt | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ReceiptReversal | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Refund | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RefundReversal | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Clinical

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Clinical/Services/ClinicalPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| Allergy | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| AntimicrobialApproval | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| BirthRecord | BabyPatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| BirthRecord | MotherPatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ClinicalNote | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ClinicalOrder | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ControlledDrugRegisterEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DeathRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Diagnosis | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DischargeSummary | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| DoctorHandover | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| EmergencyCase | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Encounter | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| EncounterCoding | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Immunization | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| MedicalRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| MlcRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NoKnownAllergiesStatement | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NoMedicinesPrescribed | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NotifiableCase | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PackageBooking | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PatientAlert | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Prescription | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ProcedureRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RecordRequest | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ResultReview | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| VitalSigns | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| VitalsNotTaken | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| WoundCertificate | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Diagnostics

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Diagnostics/Services/DiagnosticsPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| CardiologyReport | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| CardiologyStudy | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| CriticalCallLog | PatientId | Kept | The record of a critical value telephoned, kept with the result it was for, which is kept as issued. | |
| FormF | PatientId | Kept | A PCPNDT Form F: a statutory register entry, kept as filed with the scan it was for. | |
| ImagingStudy | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| LabOrder | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| LabReport | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| LabResult | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| LabSample | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| RadiologyReport | PatientId | Kept | Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords. | |
| UnmatchedLabResult | PatientId | Kept | An analyser's result that matched no tube: the patient it was thought to be is the lab's clue, kept as recorded. | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Engagement

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Engagement/Services/EngagementPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| CampaignRecipient | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Complaint | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| FeedbackInvitation | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| FeedbackResponse | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| FollowUpTask | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Lead | ConvertedPatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PatientSpendEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Inpatient

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Inpatient/Services/InpatientPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| Admission | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| Bed | ReservedForPatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| CarePlanProblem | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ConsultantVisit | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| EarlyWarningEscalation | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| IntakeOutputEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| MedicationAdministration | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| MedicationOrder | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NursingAssessment | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NursingNote | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| NursingSafetyEvent | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RestraintCheck | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RestraintEpisode | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ShiftHandover | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| TransferRequest | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Interop

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Interop/Services/InteropPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| AbdmAbhaVerification | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmConsent | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmConsentArtefact | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmConsentRequest | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmDiscovery | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmHealthInformationRequest | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmLinkRequest | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmLinkedCareContext | PatientId | Kept | A care context linked to the patient's ABHA under its reference number, which their PHR app holds; the export follows the merge link forward. | |
| AbdmProfileShare | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmReceivedRecord | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| AbdmTransfer | PatientId | Kept | An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). | |
| SmartAccessToken | PatientId | Kept | A minutes-long SMART token, refused once its patient is merged (SmartAuthorization). | |
| SmartAuthorizationCode | PatientId | Kept | A single-use, ten-minute SMART code, refused once its patient is merged (SmartAuthorization). | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Patients

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Patients/Services/PatientsPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| BreakGlassAccess | PatientId | Kept | An audited emergency opening of that record by one user: a record of access to it, not of the patient's care. | |
| DowntimeNumber | PatientId | Kept | A number of a paper downtime block: the register of what was issued, and for which record it was entered. | |
| DowntimeUhid | PatientId | Kept | The UHID issued on paper for that record: the duplicate's own number. | |
| PortalFamilyCode | PatientId | Kept | A minutes-long code for a family member, left to expire. | |
| PortalLink | PatientId | Kept | A seven-day link to the portal sent to the record's number, no longer honoured once the record is merged. | |
| Enquiry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| PatientConsent | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| PatientDocument | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| PatientIdentityCheck | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| PatientPhoneChange | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| PortalFamilyLink | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| QueueToken | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| StoredFile | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| Visit | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| VisitJourneyOverride | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |
| VisitorPass | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientRegistrationService`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Pharmacy

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Pharmacy/Services/PharmacyPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| AdrReport | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| ControlledDrugRegisterEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| IpIssue | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PharmacyQueueEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PharmacySale | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| PharmacySaleReturn | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RefillRequest | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| WardIndent | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| WardReturn | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Platform (platform map, not a module)

Source: `src/server/HyFib.HealthCare360.Platform/Contracts/PlatformPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| ApprovalRequest | PatientId | Kept | A decision asked for about that record (the merge itself among them), kept as it was asked. | |
| AuditEvent | PatientId | Kept | The audit trail: append-only and hash-chained. The merge's own entry names both records. | |
| NotificationLog | PatientId | Kept | A log of messages as they were sent to that UHID's contacts, with their delivery receipts. | |
| User | PatientId | Kept | A portal account's patient is followed forward at sign-in (PortalAccountPatient.FollowAsync). | |
| WhatsAppOptIn | PatientId | Kept | Consent to WhatsApp reminders goes by phone number; the patient is noted for context only. | |
| WitnessConfirmation | PatientId | Kept | Who witnessed what, for the record it was used for within minutes of being given. | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Privacy

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Privacy/Services/PrivacyPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| BreachAffectedPatient | PatientId | Kept | Who a breach affected, as notified at the time: a record of the breach, not of the patient's care. | |
| ErasureReplay | PatientId | Kept | An erasure to replay after a restore, for exactly the record it erased. | |
| ConsentArtefact | PatientId | Moved | _No reason declared (`Moves`); moved by `PrivacyPatientsMergedHandler`._ | |
| DataRequest | PatientId | Moved | _No reason declared (`Moves`); moved by `PrivacyPatientsMergedHandler`._ | |
| GuardianConsent | PatientId | Moved | _No reason declared (`Moves`); moved by `PrivacyPatientsMergedHandler`._ | |
| Nominee | PatientId | Moved | _No reason declared (`Moves`); moved by `PrivacyPatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Quality

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Quality/Services/QualityPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| DeviceEpisode | PatientId | Moved | _No reason declared (`Moves`); moved by `QualityPatientsMergedHandler`._ | |
| HaiCase | PatientId | Moved | _No reason declared (`Moves`); moved by `QualityPatientsMergedHandler`._ | |
| Incident | PatientId | Moved | _No reason declared (`Moves`); moved by `QualityPatientsMergedHandler`._ | |
| MvpiReport | PatientId | Moved | _No reason declared (`Moves`); moved by `QualityPatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Scheduling

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Scheduling/Services/SchedulingPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| Appointment | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| WaitlistEntry | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: SpecialtyCare

Source: `src/server/Modules/HyFib.HealthCare360.Modules.SpecialtyCare/Services/SpecialtyCarePatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| AdmissionRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| AnaesthesiaRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| BloodIssue | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| BloodRequest | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| CrossMatch | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| DialysisPatientProfile | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| DialysisSession | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| Dialyzer | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| Donation | ReplacementForPatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| MtpCase | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| OperationNote | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| PhysioAssessment | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| PhysioReferral | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| PhysioSession | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| RecoveryRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| SurgeryBooking | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| SurgeryMaterial | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| Transfusion | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| TransfusionReaction | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |
| TreatmentPlan | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientMergeHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: SupportServices

Source: `src/server/Modules/HyFib.HealthCare360.Modules.SupportServices/Services/SupportServicesPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| AmbulanceTrip | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |
| BodyRecord | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |
| CanteenSale | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |
| DietOrder | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |
| PlannedMeal | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |
| SetIssue | PatientId | Moved | _No reason declared (`Moves`); moved by `SupportServicesPatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: Tasks

Source: `src/server/Modules/HyFib.HealthCare360.Modules.Tasks/Services/TasksPatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| WorkItem | PatientId | Moved | _No reason declared (`Moves`); moved by `TasksPatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

---

## Module: VirtualCare

Source: `src/server/Modules/HyFib.HealthCare360.Modules.VirtualCare/Services/VirtualCarePatientMergeMap.cs`

| Table or entity | Column | Decision | Reason (as written in the source) | OK? |
|---|---|---|---|---|
| RpmAlert | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RpmDevice | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RpmEnrollment | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| RpmReading | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |
| TelehealthSession | PatientId | Moved | _No reason declared (`Moves`); moved by `PatientsMergedHandler`._ | |

Confirmed by ______________________ (module owner)   Date __________

