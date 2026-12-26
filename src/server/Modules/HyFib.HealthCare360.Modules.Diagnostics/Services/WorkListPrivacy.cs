using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// What the department's work lists show of a patient whose chart the user may not open (EHR-07,
/// <see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the bed board, the doctor's worklist, the ward round and the OPD
/// queue show it. The lists are the lab worklist, the phlebotomy list, the accession list, the report list, outsourced
/// tests, unmatched analyser results, the critical call register, the radiology and cardiology study lists and reporting
/// worklists and the modality worklist's JSON; and a tube found by its barcode:
/// <list type="bullet">
/// <item>a restricted (VIP) record reads "Restricted patient". The UHID, the age and sex, the accession and tube numbers
/// and the test or study stay, so the bench still matches the sample and the patient by UHID and barcode. Its clinical
/// free text is left out (a critical call's finding and notes), and so is what would name the patient another way (the
/// patient's name and UHID in an analyser's patient mismatch, a date of birth);</item>
/// <item>a record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its
/// name and UHID, and what the department's own pages show of it (a critical call's finding); only free text the bench
/// does not need goes (a critical call's notes).</item>
/// </list>
/// Nothing says why: a row is marked restricted or confidential, not with the category. Whoever may open restricted
/// records, or has break-the-glass running for the patient, sees the row as before. The PCPNDT Form F register is not one
/// of these lists: it is statutory, and names every woman in full to the holders of its own permission.
/// Every list is recorded as the visit list is (A-1, <c>visit.searched</c>): what was listed or searched for, how many
/// matched and whom it showed; a refresh of the same view by the same user records nothing new (<see cref="RepeatWindow"/>).
/// </summary>
internal sealed class WorkListPrivacy(
    PatientAccessGuard guard, IAuditLogger audit, IClusterStore store, IMemoryCache cache, ICurrentUser user, TimeProvider time,
    ILogger<WorkListPrivacy> logger)
{
    /// <summary>What a restricted (VIP) record's name reads, as on the bed board and the doctor's worklist.</summary>
    public const string RestrictedName = "Restricted patient";

    /// <summary>Clinical text a restricted record's row must show something for.</summary>
    public const string RestrictedText = "Restricted record";

    /// <summary>
    /// How long one user's same view of a list (the same list, search, filters and page, showing the same patients) is
    /// recorded once. The screens fetch their lists again every minute and on every live event; such a refresh shows the user
    /// nothing new, so it records nothing new, while a new search, page or patient on the page does. The bed board, the ward
    /// round and the OPD queue record nothing per refresh either.
    /// </summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(15);

    /// <summary>Which of <paramref name="patientIds"/> have a chart the user may not open, and how their rows read.</summary>
    public async Task<WithheldCharts> WithheldAsync(IEnumerable<Guid?> patientIds, CancellationToken ct) =>
        new(await guard.WithheldChartsAsync([.. patientIds.OfType<Guid>().Distinct()], ct));

    /// <inheritdoc cref="WithheldAsync(IEnumerable{Guid?}, CancellationToken)"/>
    public Task<WithheldCharts> WithheldAsync(IEnumerable<Guid> patientIds, CancellationToken ct) =>
        WithheldAsync(patientIds.Select(id => (Guid?)id), ct);

    /// <summary>
    /// Records that the user listed, or searched, a work list (<paramref name="list"/>, "the lab worklist"): a list shows
    /// names, UHIDs and ages, so who saw it, what they asked for and whom it showed is PHI access, as a patient search is.
    /// The same view by the same user within <see cref="RepeatWindow"/>, on any server, is recorded once.
    /// </summary>
    /// <param name="action">The audit action, "lab.worklist.searched".</param>
    /// <param name="list">The list, as the summary names it.</param>
    /// <param name="term">The search term, or null for a plain list.</param>
    /// <param name="filters">The list's other filters, as asked for.</param>
    /// <param name="page">The page shown, or null for a list that has none.</param>
    /// <param name="matched">How many rows matched.</param>
    /// <param name="shown">The patients the page showed.</param>
    public async Task ListedAsync(
        string action, string list, string? term, object? filters, int? page, long matched, IEnumerable<Guid?> shown, CancellationToken ct)
    {
        var patients = shown.OfType<Guid>().Distinct().Order().ToList();
        var view = user.UserId is { } userId ? RepeatKey(userId, action, term, filters, page, patients) : null;
        if (view is not null && await RecordedAsync(view, ct))
        {
            return;
        }

        // A full Aadhaar number typed in the search box is recorded masked.
        var audited = AadhaarCustody.AuditedTerm(term);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, action, audited is null ? $"Listed {list}" : $"Searched {list} for \"{audited}\"")
        {
            Details = new { term = audited, filters, page, matched, shown = patients },
        }, ct);
        if (view is not null)
        {
            await RememberAsync(view);
        }
    }

    /// <inheritdoc cref="ListedAsync(string, string, string?, object?, int?, long, IEnumerable{Guid?}, CancellationToken)"/>
    public Task ListedAsync(
        string action, string list, string? term, object? filters, int? page, long matched, IEnumerable<Guid> shown, CancellationToken ct) =>
        ListedAsync(action, list, term, filters, page, matched, shown.Select(id => (Guid?)id), ct);

    /// <summary>
    /// The key of one user's view of a list: who, which list, the search, the filters, the page and the patients shown, in any
    /// order. A hash, so the store keeps nothing of the search or the patients. It is not keyed: what it hashes is in the
    /// view's own audit entry, in the same database, already.
    /// </summary>
    internal static string RepeatKey(Guid userId, string action, string? term, object? filters, int? page, IEnumerable<Guid> patients)
    {
        var view = JsonSerializer.Serialize(new { userId, action, term, filters, page, patients = patients.Distinct().Order() });
        return "worklist-audit:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(view)));
    }

    /// <summary>
    /// Whether the user's same view was recorded within <see cref="RepeatWindow"/>, by this server or another
    /// (<see cref="IClusterStore"/>). Should the store fail, it was not: a duplicate in the trail is better than a view
    /// missing from it.
    /// </summary>
    private async Task<bool> RecordedAsync(string view, CancellationToken ct)
    {
        if (cache.TryGetValue(view, out DateTimeOffset until) && time.GetUtcNow() < until)
        {
            return true;
        }

        try
        {
            return await store.GetCountAsync(view, ct) > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not learn whether a work list view was recorded already; it is recorded again");
            return false;
        }
    }

    /// <summary>
    /// Remembers a view once its entry is written, and never before: a request that fails or is cancelled on the way (a
    /// screen's refetch cancels the one still running) leaves the next view to be recorded. Once this server knows of one
    /// it asks the store no more until the window is over. Should the store fail, another server may record it again.
    /// </summary>
    private async Task RememberAsync(string view)
    {
        var until = time.GetUtcNow() + RepeatWindow;
        try
        {
            until = (await store.IncrementAsync(view, RepeatWindow, CancellationToken.None)).WindowEndsAt;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not share that a work list view was recorded; another server may record it again");
        }

        cache.Set(view, until, RepeatWindow);
    }
}

/// <summary>The charts a work list withholds from the user, and how their rows read (<see cref="WorkListPrivacy"/>).</summary>
internal sealed class WithheldCharts(IReadOnlyDictionary<Guid, ChartWithholding> charts)
{
    /// <summary>A restricted (VIP) record the user may not open: its name reads "Restricted patient".</summary>
    public bool IsRestricted(Guid? patientId) => patientId is { } id && charts.TryGetValue(id, out var why) && why == ChartWithholding.Restricted;

    /// <summary>A record in a sensitive category the user does not hold: its name stays, free text the bench does not need goes.</summary>
    public bool IsConfidential(Guid? patientId) => patientId is { } id && charts.TryGetValue(id, out var why) && why == ChartWithholding.Confidential;

    /// <summary>Either: the row leaves out free text the bench does not need.</summary>
    public bool Withholds(Guid? patientId) => patientId is { } id && charts.ContainsKey(id);

    /// <summary>The name the row shows.</summary>
    public string Name(Guid patientId, string name) => IsRestricted(patientId) ? WorkListPrivacy.RestrictedName : name;

    /// <inheritdoc cref="Name(Guid, string)"/>
    public string? Name(Guid? patientId, string? name) => IsRestricted(patientId) ? WorkListPrivacy.RestrictedName : name;

    /// <summary>Free text the row may go without: none for a withheld chart.</summary>
    public string? Text(Guid? patientId, string? text) => Withholds(patientId) ? null : text;
}
