using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// What the department's work lists show of a patient whose chart the user may not open (EHR-07,
/// <see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the bed board, the doctor's worklist, the ward round and the OPD
/// queue show it. The lists are the lab worklist, the phlebotomy list, the accession list, the report list, outsourced
/// tests, unmatched analyser results, the critical call register, the radiology and cardiology study lists and reporting
/// worklists and the modality worklist's JSON; and a tube found by its barcode:
/// <list type="bullet">
/// <item>a restricted (VIP) record reads "Restricted patient". The UHID, the age and sex, the accession and tube numbers
/// and the test or study stay, so the bench still matches the sample and the patient by UHID and barcode;</item>
/// <item>a record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its
/// name and UHID.</item>
/// </list>
/// Either way the clinical free text is left out (a critical call's finding and notes), and so is what would name a
/// restricted patient another way (the analyser's word on the sample's patient).
/// Nothing says why: a row is marked restricted or confidential, not with the category. Whoever may open restricted
/// records, or has break-the-glass running for the patient, sees the row as before. The PCPNDT Form F register is not one
/// of these lists: it is statutory, and names every woman in full to the holders of its own permission.
/// Every list is recorded as the visit list is (A-1, <c>visit.searched</c>): what was listed or searched for, how many
/// matched and whom it showed.
/// </summary>
internal sealed class WorkListPrivacy(PatientAccessGuard guard, IAuditLogger audit)
{
    /// <summary>What a restricted (VIP) record's name reads, as on the bed board and the doctor's worklist.</summary>
    public const string RestrictedName = "Restricted patient";

    /// <summary>Clinical text a restricted record's row must show something for.</summary>
    public const string RestrictedText = "Restricted record";

    /// <summary>Clinical text a confidential record's row must show something for.</summary>
    public const string ConfidentialText = "Confidential record";

    /// <summary>Which of <paramref name="patientIds"/> have a chart the user may not open, and how their rows read.</summary>
    public async Task<WithheldCharts> WithheldAsync(IEnumerable<Guid?> patientIds, CancellationToken ct) =>
        new(await guard.WithheldChartsAsync([.. patientIds.OfType<Guid>().Distinct()], ct));

    /// <inheritdoc cref="WithheldAsync(IEnumerable{Guid?}, CancellationToken)"/>
    public Task<WithheldCharts> WithheldAsync(IEnumerable<Guid> patientIds, CancellationToken ct) =>
        WithheldAsync(patientIds.Select(id => (Guid?)id), ct);

    /// <summary>
    /// Records that the user listed, or searched, a work list (<paramref name="list"/>, "the lab worklist"): a list shows
    /// names, UHIDs and ages, so who saw it, what they asked for and whom it showed is PHI access, as a patient search is.
    /// </summary>
    /// <param name="action">The audit action, "lab.worklist.searched".</param>
    /// <param name="list">The list, as the summary names it.</param>
    /// <param name="term">The search term, or null for a plain list.</param>
    /// <param name="filters">The list's other filters, as asked for.</param>
    /// <param name="page">The page shown, or null for a list that has none.</param>
    /// <param name="matched">How many rows matched.</param>
    /// <param name="shown">The patients the page showed.</param>
    public Task ListedAsync(
        string action, string list, string? term, object? filters, int? page, long matched, IEnumerable<Guid?> shown, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, action, term is null ? $"Listed {list}" : $"Searched {list} for \"{term}\"")
        {
            Details = new { term, filters, page, matched, shown = shown.OfType<Guid>().Distinct().ToList() },
        }, ct);

    /// <inheritdoc cref="ListedAsync(string, string, string?, object?, int?, long, IEnumerable{Guid?}, CancellationToken)"/>
    public Task ListedAsync(
        string action, string list, string? term, object? filters, int? page, long matched, IEnumerable<Guid> shown, CancellationToken ct) =>
        ListedAsync(action, list, term, filters, page, matched, shown.Select(id => (Guid?)id), ct);
}

/// <summary>The charts a work list withholds from the user, and how their rows read (<see cref="WorkListPrivacy"/>).</summary>
internal sealed class WithheldCharts(IReadOnlyDictionary<Guid, ChartWithholding> charts)
{
    /// <summary>A restricted (VIP) record the user may not open: its name reads "Restricted patient".</summary>
    public bool IsRestricted(Guid? patientId) => patientId is { } id && charts.TryGetValue(id, out var why) && why == ChartWithholding.Restricted;

    /// <summary>A record in a sensitive category the user does not hold: its name stays, its clinical text goes.</summary>
    public bool IsConfidential(Guid? patientId) => patientId is { } id && charts.TryGetValue(id, out var why) && why == ChartWithholding.Confidential;

    /// <summary>Either: the row leaves out the clinical free text.</summary>
    public bool Withholds(Guid? patientId) => patientId is { } id && charts.ContainsKey(id);

    /// <summary>The name the row shows.</summary>
    public string Name(Guid patientId, string name) => IsRestricted(patientId) ? WorkListPrivacy.RestrictedName : name;

    /// <inheritdoc cref="Name(Guid, string)"/>
    public string? Name(Guid? patientId, string? name) => IsRestricted(patientId) ? WorkListPrivacy.RestrictedName : name;

    /// <summary>Clinical free text the row may go without: none for a withheld chart.</summary>
    public string? Text(Guid? patientId, string? text) => Withholds(patientId) ? null : text;

    /// <summary>Clinical text the row must show something for: "Restricted record" or "Confidential record" for a withheld chart.</summary>
    public string Said(Guid? patientId, string text) =>
        IsRestricted(patientId) ? WorkListPrivacy.RestrictedText : IsConfidential(patientId) ? WorkListPrivacy.ConfidentialText : text;
}
