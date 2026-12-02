using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// What the in-patient lists show of a patient whose chart the user may not open (EHR-07,
/// <see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the bed board and the ward round show it: a restricted (VIP)
/// record is named "Restricted patient" (on a search, by its initials: <see cref="SearchName"/>); a record in a sensitive
/// category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its name, so the patient is still found
/// and served. Either way the list leaves out the clinical text the chart would refuse to show (a handover's SBAR, a dose's
/// medicine, a restraint's method, a transfer's summary), and keeps the bed, the UHID and what needs doing; the chart
/// itself opens with break-the-glass. Nothing says why. Reading such a list is PHI access: it is audited with the patients
/// it listed (<see cref="Viewed"/>). A view of one stay asks for the access its patient's record needs (<see cref="OpenStayAsync"/>).
/// </summary>
internal static class WardPrivacy
{
    /// <summary>The name a list shows for a patient: "Restricted patient" for a restricted record the user may not open.</summary>
    public static string Name(string fullName, IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId) =>
        withheld.TryGetValue(patientId, out var why) && why == ChartWithholding.Restricted ? WardRoundQueries.RestrictedName : fullName;

    /// <summary>
    /// The name a search shows for a patient: a restricted record the user may not open by its initials ("R. K. S.
    /// (restricted)", <see cref="PatientNames.Restricted"/>), as the patient search and the visit list show it, so the desk
    /// can tell two patients apart.
    /// </summary>
    public static string SearchName(string fullName, IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId) =>
        withheld.TryGetValue(patientId, out var why) && why == ChartWithholding.Restricted ? PatientNames.Restricted(fullName) : fullName;

    /// <summary>
    /// The PHI-access audit of a list read: what it was (<paramref name="summary"/>), of what (a ward, an admission), and the
    /// patients it listed, by id, those whose clinical text it left out among them.
    /// </summary>
    public static AuditEntry Viewed(
        string action, string summary, string entityType, Guid? entityId, IEnumerable<Guid> listed, IReadOnlyDictionary<Guid, ChartWithholding> withheld) =>
        new(AuditCategories.PhiAccess, action, summary)
        {
            EntityType = entityType,
            EntityId = entityId?.ToString(),
            Details = new { listed = listed.Distinct().ToList(), withheld = withheld.Keys.ToList() },
        };

    /// <summary>
    /// A view of one stay that is not the admission itself (its beds, its day charges, its consultants' visits, its transfer
    /// requests, its billing clearance, its death certificate's standing): only of a patient the user may serve, as the
    /// admission is (a restricted record needs the restricted-read permission or break-the-glass), and audited as a view of
    /// the patient's record ("Viewed <paramref name="what"/> of admission …"). The stay's patient when allowed. A view that
    /// carries clinical text also leaves it out for a chart closed to the user (<see cref="ClosedChartAsync"/>).
    /// </summary>
    public static async Task<Result<Guid>> OpenStayAsync(
        HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, Guid admissionId, string what, CancellationToken ct)
    {
        var stay = await db.Set<Admission>().AsNoTracking().Where(a => a.Id == admissionId).Select(a => new { a.PatientId, a.AdmissionNumber }).FirstOrDefaultAsync(ct);
        if (stay is null)
        {
            return Error.NotFound(nameof(Admission), admissionId);
        }

        var allowed = await guard.EnsureCanOpenAsync(stay.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        await audit.PatientRecordAccessedAsync(stay.PatientId, $"Viewed {what} of admission {stay.AdmissionNumber}", ct);
        return stay.PatientId;
    }

    /// <summary>Whether the patient's chart is closed to the user (restricted, or in a sensitive category the user does not hold).</summary>
    public static async Task<bool> ClosedChartAsync(PatientAccessGuard guard, Guid patientId, CancellationToken ct) =>
        (await guard.WithheldChartsAsync([patientId], ct)).ContainsKey(patientId);
}
