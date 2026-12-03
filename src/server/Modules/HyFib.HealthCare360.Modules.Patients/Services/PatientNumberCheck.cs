using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// The shared-number rule (<see cref="SharedNumbers"/>) decided again as a message goes out by SMS or WhatsApp. The modules
/// decide it as they queue a message about the patient's care: a protected record's report, prescription, bill, admission
/// or discharge, visit or appointment does not go to a number another patient also has. A message queued before the record
/// was put in its category (a report-ready message for a blood count released just before a reactive HIV result on the same
/// accession), or before another patient registered with the number, would otherwise still go, and a report's PDF is made
/// only as it goes, with every result released by then (DX-2). So such a message to the patient's own number is withheld
/// when the rule now keeps the record from it. So is one to a number that is no longer the patient's own (changed since it
/// was queued, a family's phone the record once had) when the record is in a protected category and the number is another
/// patient's.
/// <para>
/// Only the messages the modules hold to the rule are decided again (<see cref="CareMessages"/>); others carry a sign-in
/// code, or news the hospital sends whatever the number (a breach notice). Nor is a message to a number that is no other
/// patient's (a critical result to the doctor's phone) withheld.
/// </para>
/// </summary>
internal sealed class PatientNumberCheck(HospitalDbContext db) : IPatientNumberCheck
{
    /// <summary>The messages whose senders keep a protected record's news from a shared number when they queue them.</summary>
    internal static readonly IReadOnlySet<string> CareMessages = new HashSet<string>(StringComparer.Ordinal)
    {
        // Diagnostics: ReportDelivery.
        "lab.report_ready", "lab.report_amended",

        // Clinical: PrescriptionService (VirtualCare sends a teleconsultation's prescription with the same message).
        "prescription.shared",

        // Billing: BillSharing.
        "bill.shared",

        // In-patient: AdmissionService, DischargeService.
        "admission.admitted", "discharge.completed", "discharge.summary",

        // Patients: VisitService.
        "visit.token",

        // Scheduling: AppointmentNotifier, StrandedPatientNotifier.
        "appointment.confirmed", "appointment.reminder", "appointment.cancelled", "appointment.waitlist", "appointment.doctor_unavailable",

        // VirtualCare: TelehealthLinkSender.
        "telehealth.link",
    };

    public async Task<bool> WithholdsAsync(Guid patientId, string number, string templateKey, CancellationToken cancellationToken)
    {
        if (!CareMessages.Contains(templateKey))
        {
            return false;
        }

        var patient = await db.Set<Patient>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new { p.Phone, p.SensitiveCategories })
            .FirstOrDefaultAsync(cancellationToken);
        if (patient is null || Phone.Normalize(number) is not { } to)
        {
            return false;
        }

        if (string.Equals(Phone.Normalize(patient.Phone), to, StringComparison.Ordinal))
        {
            return await SharedNumbers.HiddenFromNumberAsync(db, patientId, cancellationToken);
        }

        // No longer the patient's own number: a protected record's news does not go to another patient's.
        return patient.SensitiveCategories != SensitiveCategory.None
            && await db.Set<Patient>().AnyAsync(p => p.Id != patientId && p.Phone == to && p.IsActive && p.MergedIntoPatientId == null, cancellationToken);
    }
}
