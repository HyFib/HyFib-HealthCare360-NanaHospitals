using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// How the pharmacy's lists and its approval requests name a patient (SECURITY.md, Restricted records). A restricted (VIP)
/// patient is named by the initials, "R. K. S. (restricted)", to a reader who may not open the record, as patient search and
/// the OPD queue name them; the UHID and the prescription, indent, issue or invoice number stay, so the counter can still
/// tell two apart and serve the patient. Opening any of them goes through the patient guard, as before. A record in a
/// sensitive category keeps its name, as on the bed board: the pharmacy serves the patient, and these lists carry nothing
/// of the chart.
/// </summary>
internal static class PharmacyPrivacy
{
    /// <summary>The patients of a list's page the reader sees only by the initials (<see cref="PatientAccessGuard.HiddenNamesAsync"/>).</summary>
    public static Task<IReadOnlySet<Guid>> HiddenAsync(PatientAccessGuard guard, IEnumerable<Guid?> patientIds, CancellationToken ct) =>
        guard.HiddenNamesAsync(patientIds.OfType<Guid>().Distinct(), ct);

    /// <summary>The name a list shows: the initials of a patient in <paramref name="hidden"/>, the name otherwise.</summary>
    public static string Name(string name, Guid? patientId, IReadOnlySet<Guid> hidden) =>
        patientId is { } id && hidden.Contains(id) ? PatientNames.Restricted(name) : name;

    /// <summary><see cref="Name(string, Guid?, IReadOnlySet{Guid})"/> for a name that may be missing (a walk-in customer's).</summary>
    public static string? OptionalName(string? name, Guid? patientId, IReadOnlySet<Guid> hidden) =>
        name is null ? null : Name(name, patientId, hidden);

    /// <summary>
    /// The patient as an approval request names them, "name (UHID)": kept and read later by whoever decides it, so a
    /// restricted patient is named by the initials whoever asked (<see cref="PatientAccessGuard.RestrictedPatientsAsync"/>).
    /// </summary>
    public static async Task<string> PartyAsync(PatientAccessGuard guard, PatientSnapshot patient, CancellationToken ct)
    {
        var restricted = await guard.RestrictedPatientsAsync([patient.Id], ct);
        return $"{(restricted.Contains(patient.Id) ? PatientNames.Restricted(patient.Name) : patient.Name)} ({patient.Uhid})";
    }
}
