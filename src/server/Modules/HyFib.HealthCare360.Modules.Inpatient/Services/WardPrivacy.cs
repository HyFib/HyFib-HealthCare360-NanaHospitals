using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// What the in-patient lists show of a patient whose chart the user may not open (EHR-07,
/// <see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the bed board and the ward round show it: a restricted (VIP)
/// record is named "Restricted patient"; a record in a sensitive category the user does not hold (HIV, mental health, MTP,
/// sexual violence) keeps its name, so the patient is still found and served. Either way the list leaves out the clinical
/// text the chart would refuse to show (a handover's SBAR, a dose's medicine, a restraint's method, a transfer's summary),
/// and keeps the bed, the UHID and what needs doing; the chart itself opens with break-the-glass. Nothing says why.
/// Reading such a list is PHI access: it is audited with the patients it listed (<see cref="Viewed"/>).
/// </summary>
internal static class WardPrivacy
{
    /// <summary>The name a list shows for a patient: "Restricted patient" for a restricted record the user may not open.</summary>
    public static string Name(string fullName, IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId) =>
        withheld.TryGetValue(patientId, out var why) && why == ChartWithholding.Restricted ? WardRoundQueries.RestrictedName : fullName;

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
}
