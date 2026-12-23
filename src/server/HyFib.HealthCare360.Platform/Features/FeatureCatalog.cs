namespace HyFib.HealthCare360.Platform.Features;

/// <summary>Setting keys of the feature switches (see <see cref="FeatureCatalog"/> and docs/modules/features.md).</summary>
public static class FeatureKeys
{
    public const string Prefix = "features.";

    // Patient services
    public const string FrontOffice = Prefix + "frontOffice";
    public const string Appointments = Prefix + "appointments";
    public const string HealthCheckups = Prefix + "healthCheckups";

    // Pharmacy and stores
    public const string Stores = Prefix + "stores";
    public const string Pharmacy = Prefix + "pharmacy";
    public const string Assets = Prefix + "assets";

    // Billing and finance
    public const string Billing = Prefix + "billing";
    public const string Insurance = Prefix + "insurance";
    public const string DoctorFees = Prefix + "doctorFees";

    // Clinical
    public const string Emr = Prefix + "emr";
    public const string Emergency = Prefix + "emergency";
    public const string MedicalRecords = Prefix + "mrd";
    public const string Stewardship = Prefix + "ams";

    // Diagnostics
    public const string Laboratory = Prefix + "laboratory";
    public const string Radiology = Prefix + "radiology";
    public const string Cardiology = Prefix + "cardiology";
    public const string BloodBank = Prefix + "bloodBank";

    // In-patient
    public const string Wards = Prefix + "wards";

    // Theatre and therapies
    public const string OperationTheatre = Prefix + "operationTheatre";
    public const string Dialysis = Prefix + "dialysis";
    public const string Physiotherapy = Prefix + "physiotherapy";
    public const string Mtp = Prefix + "mtp";

    // Support services
    public const string Cssd = Prefix + "cssd";
    public const string Dietary = Prefix + "dietary";
    public const string Canteen = Prefix + "canteen";
    public const string Linen = Prefix + "linen";
    public const string Housekeeping = Prefix + "housekeeping";
    public const string BiomedicalWaste = Prefix + "biomedicalWaste";
    public const string Mortuary = Prefix + "mortuary";
    public const string Ambulance = Prefix + "ambulance";

    // Engagement and quality
    public const string Crm = Prefix + "crm";
    public const string Feedback = Prefix + "feedback";
    public const string Quality = Prefix + "quality";

    // People
    public const string Hr = Prefix + "hr";

    // Insights
    public const string Mis = Prefix + "mis";
    public const string AiAssistant = Prefix + "aiAssistant";

    // Outside the hospital

    /// <summary>The patient portal: sign-in, registration, every portal API and online booking.</summary>
    public const string PatientPortal = Prefix + "patientPortal";

    /// <summary>Video consultations (telehealth), not remote patient monitoring.</summary>
    public const string Telehealth = Prefix + "telehealth";

    /// <summary>ABDM health records (SRS EHR-08): ABDM FHIR document export and the ABDM gateway. Off until turned on.</summary>
    public const string Abdm = Prefix + "abdm";

    public const string RemoteMonitoring = Prefix + "remoteMonitoring";
    public const string FhirApi = Prefix + "fhirApi";
}

/// <summary>A heading of the Features screen: the staff app's own grouping of its departments (MODULE-ROLLOUT-PLAN.md, section 3.2).</summary>
/// <param name="Code">How the apps name it.</param>
/// <param name="Name">The heading on screen.</param>
public sealed record FeatureSection(string Code, string Name);

/// <summary>The sections of the Features screen, in its order.</summary>
public static class FeatureSections
{
    public static FeatureSection PatientServices { get; } = new("patientServices", "Patient services");
    public static FeatureSection PharmacyAndStores { get; } = new("pharmacyAndStores", "Pharmacy and stores");
    public static FeatureSection BillingAndFinance { get; } = new("billingAndFinance", "Billing and finance");
    public static FeatureSection Clinical { get; } = new("clinical", "Clinical");
    public static FeatureSection Diagnostics { get; } = new("diagnostics", "Diagnostics");
    public static FeatureSection Inpatient { get; } = new("inpatient", "In-patient");
    public static FeatureSection TheatreAndTherapies { get; } = new("theatreAndTherapies", "Theatre and therapies");
    public static FeatureSection SupportServices { get; } = new("supportServices", "Support services");
    public static FeatureSection EngagementAndQuality { get; } = new("engagementAndQuality", "Engagement and quality");
    public static FeatureSection People { get; } = new("people", "People");
    public static FeatureSection Insights { get; } = new("insights", "Insights");
    public static FeatureSection OutsideTheHospital { get; } = new("outsideTheHospital", "Outside the hospital");

    public static IReadOnlyList<FeatureSection> All { get; } =
    [
        PatientServices, PharmacyAndStores, BillingAndFinance, Clinical, Diagnostics, Inpatient, TheatreAndTherapies, SupportServices,
        EngagementAndQuality, People, Insights, OutsideTheHospital,
    ];
}

/// <summary>
/// A part of HC360 an administrator can switch off for the whole hospital (or, through the settings store, for one
/// branch). The words are shown on the Features screen and in the answer a switched-off endpoint gives.
/// </summary>
/// <param name="Key">The setting key, <c>features.&lt;code&gt;</c>.</param>
/// <param name="Name">What the feature is called on screen.</param>
/// <param name="Description">What it does, for the administrator deciding.</param>
/// <param name="WhenOff">What stops, and what keeps working, while it is off.</param>
/// <param name="DefaultEnabled">
/// The value while nobody has set one: on for what existed before its switch, so an upgrade changes nothing; off for a
/// new feature that must be turned on deliberately (ABDM). A new hospital's database is given its first wave's switches
/// by a rollout profile instead (<see cref="RolloutProfile"/>).
/// </param>
/// <param name="OffTitle">The title of the 503 answer while it is off.</param>
/// <param name="OffDetailForStaff">What a member of staff can do about it.</param>
/// <param name="OffDetailForPatients">What a patient can do about it.</param>
public sealed record FeatureDefinition(
    string Key,
    string Name,
    string Description,
    string WhenOff,
    bool DefaultEnabled,
    string OffTitle,
    string OffDetailForStaff,
    string OffDetailForPatients)
{
    /// <summary>The key without its prefix, as the apps name it (<c>telehealth</c>, <c>patientPortal</c>).</summary>
    public string Code => Key[FeatureKeys.Prefix.Length..];

    /// <summary>Where the Features screen lists it.</summary>
    public required FeatureSection Section { get; init; }

    /// <summary>
    /// What it needs: the keys of the switches that must be on while it is on. Turning it on is refused while one of
    /// them is off, and turning one of them off is refused while it is on (<see cref="FeatureRules"/>).
    /// </summary>
    public required IReadOnlyList<string> Needs { get; init; }
}

/// <summary>Every feature switch. Adding one: a definition here, <c>.RequireFeature(...)</c> on its endpoints, and the
/// <c>feature</c> of its links in the staff app (docs/modules/features.md).</summary>
public static class FeatureCatalog
{
    /// <summary>What a member of staff meets on a department that is switched off.</summary>
    private const string StaffCanAsk = "An administrator can turn this on under Hospital setup, Features.";

    /// <summary>What a patient meets on a part of HC360 that is switched off, in the patient languages (PortalMessageTests).</summary>
    private const string PatientsCanAsk = "This is not available right now. Please contact the hospital.";

    /// <summary>What turning any department off never touches (MODULE-ROLLOUT-PLAN.md, section 3.3).</summary>
    private const string RecordsStay = "What was recorded stays, and shows again when it is turned back on.";

    // ---------------------------------------------------------------- patient services

    public static FeatureDefinition FrontOffice { get; } = Department(
        FeatureKeys.FrontOffice, FeatureSections.PatientServices, "Front office",
        "The front desk: visits and check-in, the queue and its tokens, enquiries and visitors. The patient register (UHID, "
        + "search, merge) has no switch: it is always on.",
        "No visit is opened and no token issued at the front desk, which works on paper. Patients can still be registered "
        + "and found. " + RecordsStay,
        "Front office is turned off");

    public static FeatureDefinition Appointments { get; } = Department(
        FeatureKeys.Appointments, FeatureSections.PatientServices, "Appointments",
        "Doctors' schedules, appointments booked by staff, the waitlist, and check-in, which opens the visit at the front office.",
        "No appointment is booked, moved or checked in. Appointments already booked stay in the diary. " + RecordsStay,
        "Appointments are turned off",
        FeatureKeys.FrontOffice);

    public static FeatureDefinition HealthCheckups { get; } = Department(
        FeatureKeys.HealthCheckups, FeatureSections.PatientServices, "Health check-ups",
        "Health check-up packages: booking, check-in, which opens the visit and charges the package through Billing, the "
        + "patient's itinerary through the departments, and the reviewing doctor's summary.",
        "No check-up is booked or checked in. " + RecordsStay,
        "Health check-ups are turned off",
        FeatureKeys.FrontOffice, FeatureKeys.Billing);

    // ---------------------------------------------------------------- pharmacy and stores

    public static FeatureDefinition Stores { get; } = Department(
        FeatureKeys.Stores, FeatureSections.PharmacyAndStores, "Stores and purchase",
        "Stock in each store: indents, issues, transfers, counts and adjustments; purchase orders, goods receipts and the "
        + "suppliers' accounts.",
        "No stock moves through HC360, and nothing is ordered or received in it. " + RecordsStay,
        "Stores and purchase are turned off");

    public static FeatureDefinition Pharmacy { get; } = Department(
        FeatureKeys.Pharmacy, FeatureSections.PharmacyAndStores, "Pharmacy",
        "Out-patient and in-patient dispensing and sales, the prescription queue, refills and the drug registers (H1, NDPS). "
        + "It sells from the stores' stock.",
        "Nothing is sold, dispensed or returned through HC360. " + RecordsStay,
        "The pharmacy is turned off",
        FeatureKeys.Stores);

    public static FeatureDefinition Assets { get; } = Department(
        FeatureKeys.Assets, FeatureSections.PharmacyAndStores, "Equipment and assets",
        "The asset register: equipment, its maintenance, breakdowns and calibration.",
        "No asset, maintenance job or breakdown is recorded in HC360. " + RecordsStay,
        "Equipment and assets are turned off");

    // ---------------------------------------------------------------- billing and finance

    public static FeatureDefinition Billing { get; } = Department(
        FeatureKeys.Billing, FeatureSections.BillingAndFinance, "Billing",
        "Bills, receipts, refunds and advances; in-patient accounts and final bills; tariffs and the rate list; shifts and "
        + "day-end; GST returns and Tally.",
        "No bill, receipt or refund is made in HC360, and the counters work on paper. " + RecordsStay,
        "Billing is turned off");

    public static FeatureDefinition Insurance { get; } = Department(
        FeatureKeys.Insurance, FeatureSections.BillingAndFinance, "Insurance and TPA",
        "Payers, policies, pre-authorisations, and claims made against the bills.",
        "No pre-authorisation or claim is made in HC360. " + RecordsStay,
        "Insurance and TPA are turned off",
        FeatureKeys.Billing);

    public static FeatureDefinition DoctorFees { get; } = Department(
        FeatureKeys.DoctorFees, FeatureSections.BillingAndFinance, "Doctor fees",
        "Doctors' fee rules, their share of each bill, and their payouts.",
        "No doctor's fee is worked out or paid in HC360. " + RecordsStay,
        "Doctor fees are turned off",
        FeatureKeys.Billing);

    // ---------------------------------------------------------------- clinical

    public static FeatureDefinition Emr { get; } = Department(
        FeatureKeys.Emr, FeatureSections.Clinical, "EMR and e-prescribing",
        "Doctors' consultations, notes, diagnoses, orders and e-prescriptions, their worklists, order sets and templates.",
        "Doctors cannot start a consultation, order or prescribe in HC360: they write on paper. " + RecordsStay,
        "EMR and e-prescribing are turned off");

    public static FeatureDefinition Emergency { get; } = Department(
        FeatureKeys.Emergency, FeatureSections.Clinical, "Emergency",
        "The emergency department: the ER board, triage, the doctor's first look, the disposition and the medico-legal case "
        + "register. A case opens when the front office registers an emergency visit, and its doctors write in the EMR.",
        "No emergency case is triaged, seen or closed in HC360. " + RecordsStay,
        "Emergency is turned off",
        FeatureKeys.FrontOffice, FeatureKeys.Emr);

    public static FeatureDefinition MedicalRecords { get; } = Department(
        FeatureKeys.MedicalRecords, FeatureSections.Clinical, "Medical records (MRD)",
        "The medical records department: chart tracking, the coding of diagnoses and procedures, and birth and death registration.",
        "No chart is tracked or coded, and no birth or death is registered, in HC360. " + RecordsStay,
        "Medical records are turned off");

    public static FeatureDefinition Stewardship { get; } = Department(
        FeatureKeys.Stewardship, FeatureSections.Clinical, "Antimicrobial stewardship",
        "Review of the antimicrobials doctors prescribe in the EMR against the hospital's policy.",
        "No antimicrobial is reviewed in HC360. " + RecordsStay,
        "Antimicrobial stewardship is turned off",
        FeatureKeys.Emr);

    // ---------------------------------------------------------------- diagnostics

    public static FeatureDefinition Laboratory { get; } = Department(
        FeatureKeys.Laboratory, FeatureSections.Diagnostics, "Laboratory",
        "Lab orders, samples, results and reports; the analysers, quality control and tests sent to other laboratories.",
        "No sample is collected, tested or reported in HC360. " + RecordsStay,
        "The laboratory is turned off");

    public static FeatureDefinition Radiology { get; } = Department(
        FeatureKeys.Radiology, FeatureSections.Diagnostics, "Radiology",
        "Imaging studies, their images and reports, and the PC-PNDT Form F.",
        "No study is done or reported in HC360. " + RecordsStay,
        "Radiology is turned off");

    public static FeatureDefinition Cardiology { get; } = Department(
        FeatureKeys.Cardiology, FeatureSections.Diagnostics, "Cardiology",
        "ECG, echo, TMT and Holter studies and their reports.",
        "No heart test is done or reported in HC360. " + RecordsStay,
        "Cardiology is turned off");

    public static FeatureDefinition BloodBank { get; } = Department(
        FeatureKeys.BloodBank, FeatureSections.Diagnostics, "Blood bank",
        "Donors and donations, the stock of blood components, requests and cross-matching, issues, transfusions at the "
        + "bedside and reactions.",
        "Every blood bank screen and API answers that the blood bank is turned off: no donor, unit, request, issue or "
        + "transfusion is recorded in HC360. A doctor's blood order in the EMR is saved and printed, but makes no request on "
        + "the blood bank's list. Admissions are still followed, so the blood bank knows who is in a bed when it is turned "
        + "on. A unit being transfused still holds its patient's discharge, and the ward can end it only while the blood "
        + "bank is on: end the units running before turning it off. " + RecordsStay,
        "The blood bank is turned off");

    // ---------------------------------------------------------------- in-patient

    public static FeatureDefinition Wards { get; } = Department(
        FeatureKeys.Wards, FeatureSections.Inpatient, "Wards, beds and nursing",
        "Admissions, beds and transfers, nursing care plans, the medication chart, early warning scores and discharge. "
        + "Admission opens the in-patient bill and discharge drafts the final one, through Billing.",
        "Nobody is admitted, moved or discharged in HC360. " + RecordsStay,
        "Wards, beds and nursing are turned off",
        FeatureKeys.Billing);

    // ---------------------------------------------------------------- theatre and therapies

    public static FeatureDefinition OperationTheatre { get; } = Department(
        FeatureKeys.OperationTheatre, FeatureSections.TheatreAndTherapies, "Operation theatre",
        "Surgery bookings, the theatre list, the surgical safety checklist, anaesthesia, the operation record and recovery.",
        "No surgery is booked or recorded in HC360. " + RecordsStay,
        "The operation theatre is turned off");

    public static FeatureDefinition Dialysis { get; } = Department(
        FeatureKeys.Dialysis, FeatureSections.TheatreAndTherapies, "Dialysis",
        "Dialysis patients and their infection status, the machines, the schedule and the sessions.",
        "Every dialysis screen and API answers that dialysis is turned off: no patient is enrolled and no session is "
        + "scheduled or recorded in HC360. " + RecordsStay,
        "Dialysis is turned off");

    public static FeatureDefinition Physiotherapy { get; } = Department(
        FeatureKeys.Physiotherapy, FeatureSections.TheatreAndTherapies, "Physiotherapy",
        "Physiotherapy referrals, plans and sessions.",
        "No physiotherapy session is planned or recorded in HC360. " + RecordsStay,
        "Physiotherapy is turned off");

    public static FeatureDefinition Mtp { get; } = Department(
        FeatureKeys.Mtp, FeatureSections.TheatreAndTherapies, "MTP register",
        "The confidential register of medical terminations of pregnancy that the MTP Act requires.",
        "No termination is recorded in HC360: the register is kept on paper. " + RecordsStay,
        "The MTP register is turned off");

    // ---------------------------------------------------------------- support services

    public static FeatureDefinition Cssd { get; } = Department(
        FeatureKeys.Cssd, FeatureSections.SupportServices, "CSSD",
        "Central sterile supply: instrument sets, wash cycles, sterilisation loads and their indicators, and issues to the "
        + "theatres and wards.",
        "No set is washed, sterilised or issued through HC360. " + RecordsStay,
        "CSSD is turned off");

    public static FeatureDefinition Dietary { get; } = Department(
        FeatureKeys.Dietary, FeatureSections.SupportServices, "Dietary",
        "Diet orders for patients in a bed, meal plans and deliveries to the wards.",
        "No diet is ordered and no meal planned in HC360. " + RecordsStay,
        "Dietary is turned off",
        FeatureKeys.Wards);

    public static FeatureDefinition Canteen { get; } = Department(
        FeatureKeys.Canteen, FeatureSections.SupportServices, "Canteen",
        "The canteen's sales, staff credit and day book, and the food ordered from the QR codes at the beds.",
        "Nothing is sold at the canteen through HC360, and the QR codes at the beds take no orders. " + RecordsStay,
        "The canteen is turned off");

    public static FeatureDefinition Linen { get; } = Department(
        FeatureKeys.Linen, FeatureSections.SupportServices, "Linen",
        "Linen issued to the wards, returned and sent to the laundry.",
        "No linen is issued or sent to the laundry through HC360. " + RecordsStay,
        "Linen is turned off");

    public static FeatureDefinition Housekeeping { get; } = Department(
        FeatureKeys.Housekeeping, FeatureSections.SupportServices, "Housekeeping",
        "Cleaning tasks, the turnaround of beds and checklists.",
        "No cleaning task is made or done in HC360. " + RecordsStay,
        "Housekeeping is turned off");

    public static FeatureDefinition BiomedicalWaste { get; } = Department(
        FeatureKeys.BiomedicalWaste, FeatureSections.SupportServices, "Bio-medical waste",
        "Bio-medical waste by colour category, from its collection to the authorised handler.",
        "No waste is recorded in HC360. " + RecordsStay,
        "Bio-medical waste is turned off");

    public static FeatureDefinition Mortuary { get; } = Department(
        FeatureKeys.Mortuary, FeatureSections.SupportServices, "Mortuary",
        "Bodies received, kept and released, with the papers for their release.",
        "No body is received or released in HC360. " + RecordsStay,
        "The mortuary is turned off");

    public static FeatureDefinition Ambulance { get; } = Department(
        FeatureKeys.Ambulance, FeatureSections.SupportServices, "Ambulance",
        "Ambulance requests, trips and the fleet.",
        "No ambulance is sent through HC360. " + RecordsStay,
        "Ambulance is turned off");

    // ---------------------------------------------------------------- engagement and quality

    public static FeatureDefinition Crm { get; } = Department(
        FeatureKeys.Crm, FeatureSections.EngagementAndQuality, "CRM",
        "Patient relations: leads, campaigns, follow-up calls and referrals.",
        "No lead, campaign or follow-up call is made in HC360. " + RecordsStay,
        "CRM is turned off");

    public static FeatureDefinition Feedback { get; } = Department(
        FeatureKeys.Feedback, FeatureSections.EngagementAndQuality, "Feedback",
        "Patients' feedback forms and answers, and their complaints.",
        "No feedback is asked for and no complaint is recorded in HC360. " + RecordsStay,
        "Feedback is turned off");

    public static FeatureDefinition Quality { get; } = Department(
        FeatureKeys.Quality, FeatureSections.EngagementAndQuality, "Quality (IRMS)",
        "Incidents and their investigation, CAPA, risks, audits, quality indicators and infection surveillance.",
        "No incident, audit or indicator is recorded in HC360. " + RecordsStay,
        "Quality (IRMS) is turned off");

    // ---------------------------------------------------------------- people

    public static FeatureDefinition Hr { get; } = Department(
        FeatureKeys.Hr, FeatureSections.People, "HR, attendance and payroll",
        "Employees, rosters, attendance from the biometric devices, leave, overtime, payroll and statutory returns.",
        "No attendance, leave or payroll is recorded in HC360. " + RecordsStay,
        "HR, attendance and payroll are turned off");

    // ---------------------------------------------------------------- insights

    public static FeatureDefinition Mis { get; } = Department(
        FeatureKeys.Mis, FeatureSections.Insights, "MIS and BI",
        "Reports, dashboards, KPI targets and scheduled reports across the departments.",
        "No report or dashboard is shown or sent. " + RecordsStay,
        "MIS and BI are turned off");

    public static FeatureDefinition AiAssistant { get; } = Department(
        FeatureKeys.AiAssistant, FeatureSections.Insights, "AI assistant",
        "The AI assistant's drafts and summaries, where an AI service is set up.",
        "The AI assistant is not offered anywhere. " + RecordsStay,
        "The AI assistant is turned off");

    // ---------------------------------------------------------------- outside the hospital

    public static FeatureDefinition PatientPortal { get; } = new(
        FeatureKeys.PatientPortal,
        "Patient portal",
        "Patients and their families sign in on their own phone or computer to book appointments, pay bills, see reports and "
        + "prescriptions, and join video consultations.",
        "Patients cannot sign in, register or book appointments online, and anyone already signed in sees that the portal "
        + "is not available. Report and prescription checks from QR codes, feedback and unsubscribe links, and video "
        + "consultation links sent by SMS keep working.",
        DefaultEnabled: true,
        "The patient portal is turned off",
        "Patients cannot use the portal right now. An administrator can turn it back on under Hospital setup, Features.",
        "The patient portal is not available right now. Please contact the hospital.")
    {
        Section = FeatureSections.OutsideTheHospital,
        Needs = [],
    };

    /// <summary>A video consultation is a booked appointment: booking one makes its session (TelehealthEventHandlers).</summary>
    public static FeatureDefinition Telehealth { get; } = new(
        FeatureKeys.Telehealth,
        "Video consultations",
        "Doctors see patients over video. Patients join from the portal or from a link sent by SMS or WhatsApp.",
        "Video consultations disappear from the menus and nobody can join one. New appointments are in person only. Video "
        + "appointments already booked stay in the diary for the front office to move to an in-person visit or cancel. "
        + "Remote patient monitoring is not affected.",
        DefaultEnabled: true,
        "Video consultations are turned off",
        "Book an in-person visit instead. An administrator can turn video consultations back on under Hospital setup, Features.",
        "Video consultations are not available right now. Please contact the hospital to see the doctor in person.")
    {
        Section = FeatureSections.OutsideTheHospital,
        Needs = [FeatureKeys.Appointments],
    };

    /// <summary>
    /// ABDM health records (SRS EHR-08). New, and it sends records outside the hospital once the gateway is live, so it
    /// starts off: an administrator turns it on when the hospital is registered with ABDM.
    /// </summary>
    public static FeatureDefinition Abdm { get; } = new(
        FeatureKeys.Abdm,
        "ABDM health records",
        "Discharge summaries, lab reports, out-patient consultation notes and prescriptions are exported as ABDM health "
        + "records (FHIR documents of the national implementation guide) carrying the patient's ABHA number, for the "
        + "Ayushman Bharat Digital Mission. Sending them to ABDM also needs the hospital's ABDM gateway credentials.",
        "Nothing is exported for ABDM. ABHA numbers and addresses are still recorded at registration and stay on the "
        + "patient record, and printed documents are not affected.",
        DefaultEnabled: false,
        "ABDM health records are turned off",
        "An administrator can turn them on under Hospital setup, Features.",
        PatientsCanAsk)
    {
        Section = FeatureSections.OutsideTheHospital,
        Needs = [],
    };

    public static FeatureDefinition RemoteMonitoring { get; } = Department(
        FeatureKeys.RemoteMonitoring, FeatureSections.OutsideTheHospital, "Remote monitoring",
        "Remote patient monitoring: enrolments, devices, the readings they send and the alerts on them. Not video consultations.",
        "No patient is enrolled and no reading is taken in. " + RecordsStay,
        "Remote monitoring is turned off");

    public static FeatureDefinition FhirApi { get; } = Department(
        FeatureKeys.FhirApi, FeatureSections.OutsideTheHospital, "FHIR API for other providers",
        "The FHIR R4 API (/fhir/r4) and its SMART sign-in, through which other providers' systems read records.",
        "Other providers' systems cannot read records through the FHIR API. " + RecordsStay,
        "The FHIR API is turned off");

    /// <summary>Every switch, section by section in the Features screen's order.</summary>
    public static IReadOnlyList<FeatureDefinition> All { get; } =
    [
        FrontOffice, Appointments, HealthCheckups,
        Stores, Pharmacy, Assets,
        Billing, Insurance, DoctorFees,
        Emr, Emergency, MedicalRecords, Stewardship,
        Laboratory, Radiology, Cardiology, BloodBank,
        Wards,
        OperationTheatre, Dialysis, Physiotherapy, Mtp,
        Cssd, Dietary, Canteen, Linen, Housekeeping, BiomedicalWaste, Mortuary, Ambulance,
        Crm, Feedback, Quality,
        Hr,
        Mis, AiAssistant,
        PatientPortal, Telehealth, Abdm, RemoteMonitoring, FhirApi,
    ];

    /// <summary>The feature with this setting key, or null.</summary>
    public static FeatureDefinition? Find(string key) => All.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    /// <summary>The feature with this setting key; a key outside the catalogue is a programming error.</summary>
    public static FeatureDefinition Get(string key) =>
        Find(key) ?? throw new ArgumentOutOfRangeException(nameof(key), key, "Not a feature in the catalogue (FeatureCatalog.All).");

    /// <summary>The feature with this code (<c>bloodBank</c>) or key (<c>features.bloodBank</c>), or null.</summary>
    public static FeatureDefinition? FindByCodeOrKey(string codeOrKey) => Find(codeOrKey) ?? Find(FeatureKeys.Prefix + codeOrKey);

    /// <summary>
    /// A department that worked before it had a switch: on until someone turns it off, so an upgrade changes nothing, with
    /// the refusals every department shares.
    /// </summary>
    private static FeatureDefinition Department(
        string key, FeatureSection section, string name, string description, string whenOff, string offTitle, params string[] needs) =>
        new(key, name, description, whenOff, DefaultEnabled: true, offTitle, StaffCanAsk, PatientsCanAsk)
        {
            Section = section,
            Needs = needs,
        };
}
