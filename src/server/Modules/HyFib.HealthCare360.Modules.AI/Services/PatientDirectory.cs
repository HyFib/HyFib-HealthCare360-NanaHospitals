using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.AI.Services.Privacy;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.AI.Services;

/// <summary>
/// Patient look-ups for the assistant: resolve a spoken UHID to the patient id, and gather every name and identifier on
/// file for the patient in context so the redactor can remove them before text is sent to an AI provider, with whether
/// the record is restricted (VIP) or in a sensitive category, which keeps it from every cloud model.
/// </summary>
internal sealed class PatientDirectory(HospitalDbContext db) : IPatientDirectory
{
    public async Task<Guid?> FindByUhidAsync(string uhid, CancellationToken cancellationToken)
    {
        var normalized = new string(uhid.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (normalized.Length is < 4 or > 20)
        {
            return null;
        }

        return await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Uhid == normalized && p.IsActive && p.MergedIntoPatientId == null)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The columns the AI module reads of a patient, as the query projects them (and a test applies them to a real entity).</summary>
    internal static readonly Expression<Func<Patient, PatientFacts>> Facts = p => new PatientFacts(
        p.Id, p.MergedIntoPatientId, p.FullName, p.FirstName, p.MiddleName, p.LastName, p.GuardianName, p.EmergencyContactName,
        p.Uhid, p.Phone, p.AlternatePhone, p.EmergencyContactPhone, p.Email, p.AbhaAddress, p.IsVip, p.SensitiveCategories);

    public async Task<AiPatient?> InContextAsync(Guid? patientId, CancellationToken cancellationToken)
    {
        if (patientId is not { } id)
        {
            return null;
        }

        // A record merged into another (an old link, a stale screen) is the patient of the record kept: its names, and its
        // VIP flag and categories, count as well as the duplicate's, so the duplicate's id never gets less protection.
        var records = new List<PatientFacts>();
        Guid? next = id;
        while (next is { } current && records.Count < MaxMergeDepth && records.TrueForAll(r => r.Id != current))
        {
            var record = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == current).Select(Facts).FirstOrDefaultAsync(cancellationToken);
            if (record is null)
            {
                break;
            }

            records.Add(record);
            next = record.MergedInto;
        }

        return Describe(records);
    }

    /// <summary>How many merges are followed: a chain longer than any real one, or a loop, ends there.</summary>
    private const int MaxMergeDepth = 8;

    /// <summary>
    /// The patient in context from the record asked for and, after it, each record it was merged into (null when none was
    /// found): every name and identifier of them all to remove, and confidential when any of them is.
    /// </summary>
    internal static AiPatient? Describe(IReadOnlyList<PatientFacts> records)
    {
        if (records.Count == 0)
        {
            return null;
        }

        var names = records.SelectMany(r => r.Names);
        var identifiers = new List<string?>(records.SelectMany(r => new[] { r.Uhid, r.Email, r.AbhaAddress }));
        foreach (var phone in records.SelectMany(r => r.Phones).Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            // Stored as E.164 (+919876543210) but usually spoken or typed as the national ten digits.
            identifiers.Add(phone);
            identifiers.Add(phone!.Length > 10 ? phone[^10..] : phone);
        }

        var redaction = new RedactionContext(
            names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            identifiers.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i!).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        return new AiPatient(redaction, records.Any(r => KeptFromCloud(r.IsVip, r.SensitiveCategories)));
    }

    internal sealed record PatientFacts(
        Guid Id, Guid? MergedInto, string? FullName, string? FirstName, string? MiddleName, string? LastName, string? GuardianName,
        string? EmergencyContactName, string? Uhid, string? Phone, string? AlternatePhone, string? EmergencyContactPhone, string? Email,
        string? AbhaAddress, bool IsVip, SensitiveCategory SensitiveCategories)
    {
        public string?[] Names => [FullName, FirstName, MiddleName, LastName, GuardianName, EmergencyContactName];

        public string?[] Phones => [Phone, AlternatePhone, EmergencyContactPhone];
    }

    /// <summary>
    /// A restricted (VIP) record, or one in any sensitive category (HIV, mental health, MTP, sexual violence), is kept from
    /// every cloud model, whoever asks: the categories' own laws keep them more confidential than the rest of the chart.
    /// </summary>
    internal static bool KeptFromCloud(bool isVip, SensitiveCategory categories) => isVip || categories != SensitiveCategory.None;
}
