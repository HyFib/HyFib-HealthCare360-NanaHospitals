using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The restricted-record rule (EHR-07) on the medical records and health check-up lists (the coding worklist, the chart
/// and record-request lists, the check-up bookings), as the doctor's worklist applies it (<see cref="WorklistRestriction"/>):
/// for a patient whose chart the user may not open (<see cref="PatientAccessGuard.WithheldChartsAsync"/>),
/// <list type="bullet">
/// <item>a restricted (VIP) patient is named by initials (<see cref="PatientNames.Restricted"/>), as patient search and the
/// visit list name them;</item>
/// <item>a patient in a sensitive category the user does not hold keeps the name, as on the bed board;</item>
/// <item>either way the free text that may carry clinical facts (a coder's or a request's notes, a check-up's summary) is
/// left out.</item>
/// </list>
/// The UHID stays, so the file, the request or the booking is still found and worked; opening the record asks for
/// break-the-glass.
/// </summary>
internal static class ListPrivacy
{
    /// <summary>The name a list shows for <paramref name="patientId"/>; null stays null.</summary>
    public static string? Name(IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId, string? fullName) =>
        fullName is not null && withheld.TryGetValue(patientId, out var why) && why == ChartWithholding.Restricted
            ? PatientNames.Restricted(fullName)
            : fullName;

    /// <summary>Free text of the row: left out for a patient whose chart the user may not open.</summary>
    public static string? Text(IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId, string? text) =>
        withheld.ContainsKey(patientId) ? null : text;
}
