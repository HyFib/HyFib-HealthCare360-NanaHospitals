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
/// when the rule now keeps the record from it.
/// <para>
/// Only the messages the modules hold to the rule are decided again (<see cref="CareMessages"/>); others carry a code or a
/// link, or news the hospital sends whatever the number (a breach notice). Nor is a message to anyone other than the
/// patient (a critical result to the doctor) withheld: it is not sent to the patient's number.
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
    };

    public async Task<bool> WithholdsAsync(Guid patientId, string number, string templateKey, CancellationToken cancellationToken)
    {
        if (!CareMessages.Contains(templateKey))
        {
            return false;
        }

        var phone = await db.Set<Patient>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => p.Phone)
            .FirstOrDefaultAsync(cancellationToken);
        if (Phone.Normalize(phone) is not { } own || !string.Equals(own, Phone.Normalize(number), StringComparison.Ordinal))
        {
            return false;
        }

        return await SharedNumbers.HiddenFromNumberAsync(db, patientId, cancellationToken);
    }
}
