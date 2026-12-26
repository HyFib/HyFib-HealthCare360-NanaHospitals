namespace HyFib.HealthCare360.Modules.Privacy.Domain;

/// <summary>
/// A table that holds a patient's personal data. <paramref name="Label"/> is what the patient sees. Tables that only
/// support another one (a lab result under its lab order) are listed but not counted, so the summary stays readable;
/// a counted table must have an index on its patient column (checked by the architecture tests).
/// </summary>
/// <param name="KeptAsIssued">
/// A merge keeps these records under the record they were made for when that record is merged into another, so the record
/// kept counts those of the records merged into it too, as far as whoever reads the summary may see them (<c>MergedRecords</c>).
/// Diagnostics keeps a tube, an image or a report under the UHID it was issued with; other modules keep a record of what
/// happened to that UHID as it happened (the audit trail, the messages sent to its contacts, its paper UHID, its portal
/// account). Each module's <c>IPatientMergeMap</c> says which tables a merge keeps; <c>PatientMergeCoverageTests</c> fails
/// for a counted one not marked here.
/// </param>
public sealed record PersonalDataSource(string Table, string Label, bool Counted = true, string Column = "patient_id", bool KeptAsIssued = false);

/// <summary>A group of personal data as the patient would describe it, with why it is held and on what basis.</summary>
public sealed record PersonalDataCategory(
    string Key,
    string Title,
    string Description,
    string Purpose,
    string Basis,
    PersonalDataRetention Retention,
    IReadOnlyList<PersonalDataSource> Sources);

/// <summary>Which retention period applies to a category, for the summary's "how long we keep it".</summary>
public enum PersonalDataRetention
{
    /// <summary>The medical records periods (out-patient, in-patient, medico-legal).</summary>
    MedicalRecords = 0,
    Finance,
    MessageLog,
    Audit,

    /// <summary>Kept while the portal account is open.</summary>
    WhileInUse,

    /// <summary>Kept as long as the records it relates to.</summary>
    WithRecords,
}

/// <summary>
/// Every place HC360 keeps a patient's personal data, grouped for the data summary a patient can ask for (DPDP Act s11).
/// The architecture tests fail when a table with a patient column is missing here, so the summary cannot silently fall
/// behind the database. Category keys are stable: the patient portal translates titles by key.
/// </summary>
public static class PersonalDataCatalogue
{
    public static IReadOnlyList<PersonalDataCategory> Categories { get; } =
    [
        new("registration", "Registration details",
            "Your name, date of birth, contact details, address, emergency contact, and your ABHA and Aadhaar details (an Aadhaar number you chose to give is kept encrypted, and staff see its last 4 digits).",
            "To identify you and keep all your records together.",
            "Needed to care for you; hospitals must keep patient records by law.", PersonalDataRetention.MedicalRecords,
            [
                new("patients.patients", "Duplicate registrations merged into yours", Counted: false, Column: "merged_into_patient_id"),
                new("patients.patient_identity_checks", "Identity checks with your Aadhaar fingerprint"),
                new("patients.patient_phone_changes", "Changes and checks of your mobile number, each confirmed with a code sent to the number"),
                new("patients.downtime_uhids", "Your registration on paper while the system was down", KeptAsIssued: true),
                // The visit, bill or receipt is listed under its own heading: this says it was written on paper first.
                new("patients.downtime_numbers", "Your visits, bills and receipts written on paper while the system was down", Counted: false),
                // A change that needed a second person's approval (joining two registrations, a credit note on a bill): what
                // was asked, by whom, why, and who decided. Listed, not counted: it is about records listed here already.
                new("platform.approval_requests", "Changes to your records that a second person approved or refused", Counted: false),
            ]),
        new("visits", "Visits and appointments",
            "When you came, which department and doctor you saw, your appointments and your place in the queue.",
            "To book and run your visits.",
            "Needed to provide the care you ask for.", PersonalDataRetention.MedicalRecords,
            [
                new("patients.visits", "Hospital visits"),
                new("scheduling.appointments", "Appointments"),
                new("scheduling.waitlist_entries", "Waiting-list entries"),
                new("patients.queue_tokens", "Queue tokens", Counted: false),
                // A step of an out-patient visit let go with a reason (SRS OPW-08): about the visit listed above.
                new("patients.visit_journey_overrides", "Steps of your out-patient visits let go by an administrator, with the reason", Counted: false),
                new("patients.enquiries", "Enquiries", Counted: false),
                new("patients.visitor_passes", "Visitor passes issued during your stays"),
            ]),
        new("clinical", "Consultations and health records",
            "Your consultations, clinical notes, diagnoses, procedures, allergies, vaccinations, vital signs, orders and discharge summaries.",
            "To diagnose and treat you, and to keep your medical record.",
            "Needed for your care; medical records must be kept by law.", PersonalDataRetention.MedicalRecords,
            [
                new("clinical.encounters", "Consultations"),
                new("clinical.clinical_notes", "Clinical notes"),
                new("clinical.diagnoses", "Diagnoses"),
                new("clinical.birth_records", "Births you gave", Column: "mother_patient_id"),
                new("clinical.birth_records", "Your birth in the hospital", Counted: false, Column: "baby_patient_id"),
                new("clinical.death_records", "Death certificate", Counted: false),
                new("clinical.notifiable_cases", "Notifiable-disease reports to public health (IDSP)"),
                new("clinical.emergency_cases", "Emergency department visits and their triage"),
                new("clinical.mlc_records", "Medico-legal case records"),
                new("clinical.wound_certificates", "Wound certificates of medico-legal cases"),
                new("clinical.doctor_handovers", "Doctors' handovers of your care to a covering doctor", Counted: false),
                new("clinical.antimicrobial_approvals", "Approvals and reviews of restricted antibiotics"),
                new("clinical.allergies", "Allergies"),
                new("clinical.no_known_allergies", "No-known-allergy statements", Counted: false),
                new("clinical.immunizations", "Vaccinations"),
                new("clinical.procedure_records", "Procedures and operations"),
                new("clinical.vital_signs", "Vital signs"),
                new("clinical.vitals_not_taken", "Why your vital signs were not taken at an out-patient visit", Counted: false),
                new("clinical.no_medicines_prescribed", "Consultations that ended with no medicines prescribed", Counted: false),
                new("clinical.patient_alerts", "Care alerts"),
                new("clinical.clinical_orders", "Orders for tests and treatment"),
                new("clinical.package_bookings", "Health check-up packages"),
                new("clinical.discharge_summaries", "Discharge summaries"),
                new("clinical.medical_records", "Medical record files"),
                new("clinical.encounter_codings", "Disease coding of consultations", Counted: false),
                new("clinical.result_reviews", "Doctors' reviews of your results", Counted: false),
                new("clinical.record_requests", "Requests for your medical records"),
                new("interop.abdm_link_requests", "Records linked to your ABHA", KeptAsIssued: true),
                new("interop.smart_authorization_codes", "Apps a staff member authorized to read your record", Counted: false),
                new("interop.smart_access_tokens", "Access an authorized app was given to your record", Counted: false),
                new("interop.abdm_care_contexts", "Each record linked to your ABHA", Counted: false),
                new("interop.abdm_discoveries", "Searches for your records from your ABHA app", Counted: false),
                new("interop.abdm_transfers", "Times your records were sent to another provider through ABDM", KeptAsIssued: true),
                new("interop.abdm_consents", "Your ABDM consents for other providers to see your records", Counted: false),
                new("interop.abdm_profile_shares", "Your ABHA profile shared at a registration counter", Counted: false),
                new("interop.abdm_abha_verifications", "Checks of your ABHA with ABDM at the hospital", Counted: false),
                new("interop.abdm_consent_requests", "Requests to see your records at other providers through ABDM", Counted: false),
                new("interop.abdm_consent_artefacts", "Your ABDM consents for the hospital to see your records at other providers", Counted: false),
                new("interop.abdm_health_information_requests", "Requests for your records at other providers under your ABDM consents", Counted: false),
                new("interop.abdm_received_records", "Your records received from other providers through ABDM, kept until your consent's erase date", Counted: false),
            ]),
        new("medicines", "Prescriptions and medicines",
            "Your prescriptions, the medicines the pharmacy gave you, refills and returns.",
            "To give you the right medicines safely.",
            "Needed for your care; pharmacy records are required by drug laws.", PersonalDataRetention.MedicalRecords,
            [
                new("clinical.prescriptions", "Prescriptions"),
                new("pharmacy.sales", "Pharmacy bills"),
                new("pharmacy.sale_returns", "Medicines returned", Counted: false),
                new("pharmacy.refill_requests", "Refill requests"),
                new("pharmacy.ip_issues", "Medicines issued during hospital stays"),
                new("pharmacy.ward_indents", "Ward medicine requests", Counted: false),
                new("pharmacy.adr_reports", "Reports of suspected reactions to a medicine (PvPI)"),
                new("pharmacy.ward_returns", "Ward medicine returns", Counted: false),
                new("pharmacy.queue_entries", "Pharmacy queue", Counted: false),
                new("pharmacy.controlled_drug_register", "Controlled-medicine register entries"),
                new("clinical.controlled_drug_register", "Controlled-medicine register entries"),
            ]),
        new("tests", "Tests and reports",
            "Your laboratory tests, X-rays and scans, heart tests, their results and reports.",
            "To carry out your tests and report the results to you and your doctors.",
            "Needed for your care.", PersonalDataRetention.MedicalRecords,
            [
                new("diagnostics.lab_orders", "Laboratory test orders", KeptAsIssued: true),
                new("diagnostics.lab_samples", "Laboratory samples", Counted: false, KeptAsIssued: true),
                new("diagnostics.lab_results", "Laboratory results", Counted: false, KeptAsIssued: true),
                new("diagnostics.lab_unmatched_results", "Analyser results waiting to be matched to your sample", Counted: false, KeptAsIssued: true),
                new("diagnostics.lab_reports", "Laboratory reports", KeptAsIssued: true),
                new("diagnostics.imaging_studies", "X-rays and scans", KeptAsIssued: true),
                new("diagnostics.radiology_reports", "X-ray and scan reports", KeptAsIssued: true),
                new("diagnostics.form_f", "Pregnancy ultrasound forms (PCPNDT Form F)", KeptAsIssued: true),
                new("diagnostics.cardiology_studies", "Heart tests (ECG, echo, TMT)", KeptAsIssued: true),
                new("diagnostics.cardiology_reports", "Heart test reports", KeptAsIssued: true),
                new("diagnostics.critical_call_logs", "Calls about urgent results", KeptAsIssued: true),
            ]),
        new("stays", "Hospital stays and nursing care",
            "Your admissions, the care nurses gave you, the medicines you were given and your doctors' rounds.",
            "To care for you in the hospital.",
            "Needed for your care; medical records must be kept by law.", PersonalDataRetention.MedicalRecords,
            [
                new("inpatient.admissions", "Hospital stays"),
                new("inpatient.nursing_notes", "Nursing notes"),
                new("inpatient.nursing_assessments", "Nursing assessments"),
                new("inpatient.nursing_safety_events", "Falls and pressure injuries recorded during your stay"),
                new("inpatient.restraint_episodes", "Restraints ordered during your stay: why, for how long, renewals and release"),
                new("inpatient.restraint_checks", "The nurses' checks while you were restrained"),
                new("inpatient.medication_orders", "Medicine orders during stays"),
                new("inpatient.medication_administrations", "Medicines given to you"),
                // A second nurse confirming at the screen, with their own password, a controlled medicine given to you: who,
                // when, and the dose it was used for. Listed, not counted: the dose is counted above.
                new("identity.witness_confirmations", "A second nurse's confirmations of controlled medicines given to you", Counted: false),
                new("inpatient.intake_output_entries", "Fluid intake and output"),
                new("inpatient.consultant_visits", "Doctors' rounds", Counted: false),
                new("inpatient.shift_handovers", "Nursing handovers", Counted: false),
                new("inpatient.care_plan_problems", "Your nursing care plan", Counted: false),
                new("inpatient.early_warning_escalations", "Early-warning alerts from your vital signs and the response to them", Counted: false),
                new("inpatient.transfer_requests", "Moves between wards", Counted: false),
                new("inpatient.beds", "Bed reservations", Counted: false, Column: "reserved_for_patient_id"),
            ]),
        new("procedures", "Surgery and specialty care",
            "Your surgeries and anaesthesia, blood transfusions, dialysis and physiotherapy.",
            "To plan and carry out procedures and therapy safely.",
            "Needed for your care; medical records must be kept by law.", PersonalDataRetention.MedicalRecords,
            [
                new("specialtycare.surgery_bookings", "Surgeries"),
                new("specialtycare.operation_notes", "Operation notes", Counted: false),
                new("specialtycare.anaesthesia_records", "Anaesthesia records", Counted: false),
                new("specialtycare.recovery_records", "Recovery room records", Counted: false),
                new("specialtycare.surgery_materials", "Implants and materials used", Counted: false),
                new("specialtycare.admissions", "Day-care admissions"),
                new("specialtycare.blood_requests", "Blood requests"),
                new("specialtycare.crossmatches", "Blood cross-matches", Counted: false),
                new("specialtycare.blood_issues", "Blood transfusions"),
                new("specialtycare.transfusions", "Blood transfusions: the bedside check, observations and how each ended", Counted: false),
                new("specialtycare.transfusion_reactions", "Transfusion reactions"),
                new("specialtycare.donations", "Blood donated for you", Counted: false, Column: "replacement_for_patient_id"),
                new("specialtycare.dialysis_profiles", "Dialysis plan", Counted: false),
                new("specialtycare.dialysis_sessions", "Dialysis sessions"),
                // Not counted: each comes from a line of the orders for tests and treatment, counted there.
                new("specialtycare.dialysis_orders", "Dialysis ordered by your doctor", Counted: false),
                new("specialtycare.dialyzers", "Dialysers", Counted: false),
                new("specialtycare.physio_referrals", "Physiotherapy referrals"),
                new("specialtycare.physio_assessments", "Physiotherapy assessments", Counted: false),
                new("specialtycare.physio_treatment_plans", "Physiotherapy plans", Counted: false),
                new("specialtycare.physio_sessions", "Physiotherapy sessions", Counted: false),
                // Not counted: the summary is shown to the privacy desk and to family members on the portal, and a count
                // would tell them of a termination (MTP Act s.5A). The case itself goes to her on request.
                new("specialtycare.mtp_cases", "Terminations of pregnancy (MTP)", Counted: false),
            ]),
        new("support", "Meals and support services",
            "Your diet orders and meals, canteen purchases, food ordered to your room, and the sterile instrument sets used for you.",
            "To prepare meals that suit your treatment, and to trace instruments used in your care.",
            "Needed for your care.", PersonalDataRetention.MedicalRecords,
            [
                new("supportservices.diet_orders", "Diet orders"),
                new("supportservices.planned_meals", "Planned meals", Counted: false),
                new("supportservices.canteen_sales", "Canteen purchases", Counted: false),
                new("supportservices.room_orders", "Food ordered to your room", Counted: false),
                new("supportservices.set_issues", "Sterile instrument sets", Counted: false),
                new("supportservices.body_records", "Mortuary register", Counted: false),
                new("supportservices.ambulance_trips", "Ambulance trips", Counted: false),
            ]),
        new("billing", "Bills, payments and insurance",
            "Your bills, payments, refunds, deposits, insurance policies and claims. The hospital's accounts (Tally) record your name and UHID with your bills and payments, or only your UHID if your record is restricted or confidential.",
            "To bill you, take payments and handle insurance claims.",
            "Needed to provide the service; tax law requires financial records to be kept.", PersonalDataRetention.Finance,
            [
                new("billing.bills", "Bills"),
                new("billing.charges", "Charges on bills", Counted: false),
                new("billing.charge_refusals", "Charges for your stay the hospital could not post yet", Counted: false),
                new("billing.receipts", "Payments"),
                new("billing.refunds", "Refunds"),
                new("billing.credit_notes", "Credit notes", Counted: false),
                new("billing.debit_notes", "Debit notes", Counted: false),
                new("billing.receipt_reversals", "Payments recorded that did not arrive", Counted: false),
                new("billing.refund_reversals", "Refunds recorded that were not paid out", Counted: false),
                new("billing.payment_disputes", "Payments your bank took back (chargebacks)", Counted: false),
                new("billing.patient_advances", "Advance deposits"),
                new("billing.ip_accounts", "Hospital stay accounts", Counted: false),
                new("billing.discount_approvals", "Discounts", Counted: false),
                new("billing.doctor_fee_accruals", "Doctors' fees for your care", Counted: false),
                new("billing.gateway_orders", "Online payments", Counted: false),
                new("billing.pos_transactions", "Card payments", Counted: false),
                new("billing.patient_policies", "Insurance policies"),
                new("billing.insurance_claims", "Insurance claims"),
                new("billing.pre_authorizations", "Insurance pre-authorisations"),
            ]),
        new("virtual", "Video consultations and remote monitoring",
            "Your video consultations and chat, and readings from monitoring devices at home.",
            "To see you by video and watch your readings between visits.",
            "Needed for your care, with your consent to video consultation.", PersonalDataRetention.MedicalRecords,
            [
                new("virtualcare.telehealth_sessions", "Video consultations"),
                new("virtualcare.rpm_enrollments", "Remote monitoring programmes"),
                new("virtualcare.rpm_readings", "Readings from monitoring devices"),
                new("virtualcare.rpm_alerts", "Monitoring alerts", Counted: false),
                new("virtualcare.rpm_devices", "Monitoring devices", Counted: false),
            ]),
        new("communication", "Messages, feedback and follow-up",
            "The messages we sent you, follow-up calls, the feedback you gave, complaints and health campaigns.",
            "To remind and update you, follow up after treatment, and hear your feedback.",
            "Your consent for optional messages, which you can withdraw at any time; follow-up is part of your care.",
            PersonalDataRetention.MessageLog,
            [
                new("platform.notification_logs", "Messages sent to you", KeptAsIssued: true),
                new("engagement.follow_up_tasks", "Follow-up calls"),
                new("tasks.work_items", "Hospital tasks about your visit (vitals, consultation, dispensing, billing)"),
                new("engagement.feedback_invitations", "Feedback invitations", Counted: false),
                new("engagement.feedback_responses", "Feedback you gave"),
                new("engagement.complaints", "Complaints"),
                new("engagement.campaign_recipients", "Health campaigns sent to you"),
                new("engagement.leads", "Enquiries before you registered", Counted: false, Column: "converted_patient_id"),
                new("engagement.patient_spend_entries", "Spending summary", Counted: false),
            ]),
        new("consents", "Consents",
            "What you agreed to, or refused, and when: treatment, data sharing, messages, video consultation, research.",
            "To show what you agreed to, and to respect it.",
            "Required to prove consent was given.", PersonalDataRetention.WithRecords,
            [
                new("patients.patient_consents", "Consent records"),
                new("privacy.consent_artefacts", "Consents given through a consent manager"),
                new("privacy.guardian_consents", "A parent's or guardian's consent for a child"),
                new("platform.whatsapp_opt_ins", "WhatsApp opt-ins", KeptAsIssued: true),
            ]),
        new("documents", "Documents and photos",
            "Documents you gave us or that were scanned into your record, and your photo for identification.",
            "To keep your documents with your record, and to identify you safely.",
            "Needed for your care.", PersonalDataRetention.MedicalRecords,
            [
                new("patients.patient_documents", "Documents"),
                new("platform.stored_files", "Stored files", Counted: false),
            ]),
        new("account", "Patient portal account",
            "Your portal account: the mobile number you sign in with, when you signed in, and the family members on other numbers who see your records in the portal.",
            "To let you use the patient portal securely.",
            "Your use of the portal.", PersonalDataRetention.WhileInUse,
            [
                new("identity.users", "Portal account", KeptAsIssued: true),
                new("patients.portal_family_links", "Family members who see your records in the portal"),
                new("patients.portal_family_codes", "Codes sent to let a family member see your records", Counted: false),
                new("patients.portal_links", "Links to the patient portal sent to your mobile number", KeptAsIssued: true),
            ]),
        new("safety", "Patient safety reports",
            "Reports of incidents or near misses during your care.",
            "To learn from incidents and keep patients safe.",
            "Patient safety and NABH accreditation.", PersonalDataRetention.WithRecords,
            [
                new("quality.incidents", "Safety reports that mention you"),
                // Sent outside the hospital naming you by initials, age and sex only (MvPI's reporting form).
                new("quality.mvpi_reports", "Reports of a problem with a medical device used in your care (MvPI)"),
                new("quality.device_episodes", "Lines, catheters and ventilation you had, recorded for infection surveillance"),
                new("quality.hai_cases", "Possible infections acquired in hospital, reviewed by the infection control team"),
            ]),
        new("ai", "AI assistant",
            "Times staff used the AI assistant while working on your record. Names and numbers are removed before anything is sent to it.",
            "To help staff write notes and find information; a clinician checks every result.",
            "Part of your care, with a clinician responsible for the result.", PersonalDataRetention.Audit,
            [new("ai.usage_records", "Uses of the AI assistant on your record", KeptAsIssued: true)]),
        new("access-log", "Record access log",
            "Who opened, changed, printed or exported your record, and when.",
            "To keep your record secure and find misuse.",
            "Required for security; kept tamper-evident.", PersonalDataRetention.Audit,
            [
                new("audit.audit_events", "Times your record was opened or changed", KeptAsIssued: true),
                new("patients.break_glass_grants", "Emergency access to your restricted record", KeptAsIssued: true),
            ]),
        new("privacy", "Privacy requests and notices",
            "Your requests about your data, your nominee, and notices we sent you about your data.",
            "To handle your privacy requests and keep you informed.",
            "Required by the Digital Personal Data Protection Act 2023.", PersonalDataRetention.WithRecords,
            [
                new("privacy.data_requests", "Privacy requests"),
                new("privacy.nominees", "Nominee"),
                new("privacy.breach_affected_patients", "Notices about your data", KeptAsIssued: true),
                new("privacy.erasure_replays", "Erasures carried out again after a restore from a backup", Counted: false),
            ]),
    ];

    public static IEnumerable<PersonalDataSource> Sources => Categories.SelectMany(c => c.Sources);
}
