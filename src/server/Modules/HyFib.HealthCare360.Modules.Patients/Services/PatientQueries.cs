using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>Reusable patient look-ups for this and higher-layer modules.</summary>
public static class PatientQueries
{
    /// <summary>
    /// Front-desk "type anything" search: UHID (exact/prefix), mobile number, ABHA (blind index), UHID/mobile
    /// suffix, or name words (each word must match; served by the trigram index).
    /// </summary>
    public static IQueryable<Patient> Search(this IQueryable<Patient> patients, string? term, IFieldProtector protector)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return patients;
        }

        term = term.Trim();
        var digits = new string(term.Where(char.IsAsciiDigit).ToArray());
        var hasLetters = term.Any(char.IsLetter);

        if (hasLetters && digits.Length >= 3 && !term.Contains(' ', StringComparison.Ordinal))
        {
            var uhid = term.ToUpperInvariant();
            return patients.Where(p => p.Uhid == uhid || p.Uhid.StartsWith(uhid));
        }

        if (!hasLetters && digits.Length >= 10)
        {
            var phone = Phone.Normalize(digits);
            var abhaIndexes = digits.Length == 14 ? protector.BlindIndexes(digits).ToArray() : null;
            var aadhaarIndex = digits.Length == 12 ? protector.FixedBlindIndex(digits) : null;
            return patients.Where(p => (phone != null && (p.Phone == phone || p.AlternatePhone == phone))
                                       || (abhaIndexes != null && p.AbhaNumberIndex != null && abhaIndexes.Contains(p.AbhaNumberIndex))
                                       || (aadhaarIndex != null && p.AadhaarIndex == aadhaarIndex));
        }

        if (!hasLetters && digits.Length >= 4)
        {
            // No null check on the phone: SQL's LIKE is already false for none, and the check would let PostgreSQL pick
            // "has a phone" (nearly everyone) over the trigram index.
            return patients.Where(p => p.Uhid.EndsWith(digits) || p.Phone!.EndsWith(digits));
        }

        foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4))
        {
            var like = word.ToLikePattern();
            patients = patients.Where(p => EF.Functions.ILike(p.FullName, like, QueryExtensions.LikeEscape));
        }

        return patients;
    }

    /// <summary>
    /// Summaries for a set of patients (age is computed in memory), their phone numbers in full or masked as the caller may see
    /// them (<see cref="PatientContactAccess"/>, SRS PRV-03).
    /// </summary>
    public static async Task<Dictionary<Guid, PatientSummary>> SummariesAsync(
        HospitalDbContext db, IEnumerable<Guid> ids, DateOnly today, bool fullContacts, CancellationToken ct)
    {
        var idList = ids.Distinct().ToList();
        var rows = await db.Set<Patient>().AsNoTracking()
            .Where(p => idList.Contains(p.Id))
            .Select(p => new { p.Id, p.Uhid, p.FullName, p.Gender, p.DateOfBirth, p.IsDateOfBirthEstimated, p.Phone, p.BloodGroup, p.Category, p.IsVip, p.IsDeceased, p.PhotoFileId })
            .ToListAsync(ct);

        return rows.ToDictionary(p => p.Id, p => new PatientSummary(
            p.Id, p.Uhid, p.FullName, p.Gender, p.DateOfBirth, p.DateOfBirth is { } dob ? Age.Format(dob, today) : null,
            PatientContacts.Phone(p.Phone, fullContacts), p.BloodGroup, p.Category, p.IsVip, p.IsDeceased, p.PhotoFileId,
            p.IsDateOfBirthEstimated));
    }

    public static DateOnly Today(this TimeProvider time) => DateOnly.FromDateTime(IndiaTime(time).DateTime);

    /// <summary>Current time in the hospital's time zone (IST by default).</summary>
    public static DateTimeOffset IndiaTime(TimeProvider time) => TimeZoneInfo.ConvertTime(time.GetUtcNow(), HospitalTimeZone.Zone);
}

/// <summary>
/// Enforces restricted-record rules (EHR-07): VIP/confidential patients can be opened only with the
/// <c>patients.restricted.read</c> permission or after an audited, time-boxed break-the-glass request.
/// Higher modules (EMR, billing, lab) should call <see cref="EnsureCanOpenAsync"/> before showing PHI. A break-the-glass
/// grant is a row in <c>patients.break_glass_grants</c>, so it holds on whichever API node answers (SCAL-01).
/// Whether a patient is restricted is decided in one place (<see cref="RestrictedAsync"/>) for every check and list here:
/// a duplicate merged into a restricted record is restricted too, judged by the record kept at the end of the merge chain,
/// and break-the-glass on the duplicate or on the record kept opens it.
/// </summary>
public sealed class PatientAccessGuard(
    HospitalDbContext db,
    ICurrentUser currentUser,
    IPermissionService permissions,
    IAuditLogger audit,
    INotificationService notifications,
    TimeProvider time) : IPatientRecordAccess
{
    private static readonly TimeSpan GrantDuration = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Whether the user may serve the patient: see their details, bills, orders, results in the departments. Only a
    /// restricted (VIP) record is closed here, and a duplicate merged into one (<see cref="RestrictedAsync"/>); sensitive
    /// categories close the clinical record (<see cref="EnsureCanOpenChartAsync"/>).
    /// </summary>
    public async Task<Result> EnsureCanOpenAsync(Guid patientId, CancellationToken ct)
    {
        var patient = (await StandingsAsync([patientId], ct)).SingleOrDefault();
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        return (await RestrictedAsync([patient], ct)).TryGetValue(patientId, out var recordKept)
            ? await CheckRestrictedAsync(patientId, recordKept, ct)
            : Result.Success();
    }

    /// <summary>
    /// Whether the user may open the patient's clinical record (notes, diagnoses, care, documents): closed for a restricted
    /// (VIP) record as <see cref="EnsureCanOpenAsync"/> is, and for a record in a sensitive category (HIV, mental health,
    /// MTP) unless the user holds the permission of each category it is in (R-4). Break-the-glass opens both. Both are
    /// refused in the same words (<see cref="ChartRefusal"/>), which name no category: the user refused is the one who may
    /// not know it.
    /// </summary>
    public async Task<Result> EnsureCanOpenChartAsync(Guid patientId, CancellationToken ct)
    {
        var patient = (await StandingsAsync([patientId], ct)).SingleOrDefault();
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        if ((await RestrictedAsync([patient], ct)).TryGetValue(patientId, out var recordKept))
        {
            return await CheckRestrictedAsync(patientId, recordKept, ct);
        }

        if (patient.Categories == SensitiveCategory.None)
        {
            return Result.Success();
        }

        if (currentUser.UserId is { } userId && await HoldsCategoriesAsync(userId, patient.Categories, ct))
        {
            return Result.Success();
        }

        var restricted = await CheckRestrictedAsync(patientId, patientId, ct);
        return restricted.IsSuccess
            ? restricted
            : new Error("patient.restricted", ChartRefusal, ErrorType.Forbidden)
            {
                Data = new { breakGlassAvailable = true },
            };
    }

    /// <summary>
    /// The chart's refusal of a restricted (VIP) record and of a record in a sensitive category alike: it names neither
    /// the category nor which of the two it is (SECURITY.md).
    /// </summary>
    public const string ChartRefusal = "This is a restricted record. Request emergency access (break-the-glass) if it is clinically necessary.";

    // Files are documents of the clinical record (reports, scans, letters): the chart's rules apply to them.
    // A file of a duplicate merged into another record is guarded as the record kept.
    Task<Result> IPatientRecordAccess.EnsureCanOpenAsync(Guid patientId, CancellationToken cancellationToken) =>
        EnsureCanOpenDocumentsOfRecordKeptAsync(patientId, cancellationToken);

    /// <summary>
    /// The chart's rule (<see cref="EnsureCanOpenChartAsync"/>) for a patient's documents, their list and files. The refusal
    /// is the same (403 <c>patient.restricted</c>) but names neither the sensitive category, nor documents, nor roles: the
    /// desk and the insurance desk, who may not open such a record, are not told why it is closed (SECURITY.md).
    /// <c>breakGlassAvailable</c> is true, and the message says so, only for a user who may break the glass.
    /// </summary>
    public async Task<Result> EnsureCanOpenDocumentsAsync(Guid patientId, CancellationToken ct)
    {
        return await NeutralRefusalAsync(await EnsureCanOpenChartAsync(patientId, ct), ct);
    }

    /// <summary>A <c>patient.restricted</c> refusal in the neutral wording of <see cref="RestrictedMessage"/>; any other result as it is.</summary>
    private async Task<Result> NeutralRefusalAsync(Result chart, CancellationToken ct)
    {
        if (chart.IsSuccess || chart.Error is not { Code: "patient.restricted" })
        {
            return chart;
        }

        var canBreakGlass = currentUser.UserId is { } userId && await permissions.HasPermissionAsync(userId, PatientsPermissions.BreakGlass, ct);
        return new Error("patient.restricted",
            canBreakGlass
                ? RestrictedMessage + " Request emergency access (break-the-glass) if it is clinically necessary."
                : RestrictedMessage,
            ErrorType.Forbidden)
        {
            Data = new { breakGlassAvailable = canBreakGlass },
        };
    }

    /// <summary>The neutral refusal for a restricted record: it names no category, document or role.</summary>
    public const string RestrictedMessage = "This record is restricted: only staff allowed to open it can see this.";

    /// <summary>
    /// The record that decides for this patient: the one it was merged into, following the merge links to the end of the
    /// chain (at most 10 hops, stopping on a cycle). The patient itself when it was not merged.
    /// </summary>
    public async Task<Guid> RecordKeptAsync(Guid patientId, CancellationToken ct) =>
        (await RecordsKeptAsync([patientId], ct)).GetValueOrDefault(patientId, patientId);

    /// <summary>
    /// <see cref="EnsureCanOpenAsync"/> for the patient and for the record kept when it was merged (a request's detail, erasure).
    /// A refusal uses the neutral wording, as the record that decides may not be the one the caller names.
    /// </summary>
    public async Task<Result> EnsureCanOpenRecordKeptAsync(Guid patientId, CancellationToken ct)
    {
        var own = await EnsureCanOpenAsync(patientId, ct);
        var kept = await RecordKeptAsync(patientId, ct);
        return await NeutralRefusalAsync(own.IsFailure || kept == patientId ? own : await EnsureCanOpenAsync(kept, ct), ct);
    }

    /// <summary><see cref="EnsureCanOpenDocumentsAsync"/> for the patient and for the record kept when it was merged (the data summary, files).</summary>
    public async Task<Result> EnsureCanOpenDocumentsOfRecordKeptAsync(Guid patientId, CancellationToken ct)
    {
        var own = await EnsureCanOpenDocumentsAsync(patientId, ct);
        var kept = await RecordKeptAsync(patientId, ct);
        return own.IsFailure || kept == patientId ? own : await EnsureCanOpenDocumentsAsync(kept, ct);
    }

    private const int MaxMergeHops = 10;

    /// <summary>For each patient that was merged, the record at the end of its merge chain; patients not merged are not in the answer.</summary>
    private async Task<Dictionary<Guid, Guid>> RecordsKeptAsync(IEnumerable<Guid> patientIds, CancellationToken ct)
    {
        var current = patientIds.Distinct().ToDictionary(id => id, id => id);
        var visited = current.ToDictionary(c => c.Key, c => new HashSet<Guid> { c.Key });
        for (var hop = 0; hop < MaxMergeHops; hop++)
        {
            var heads = current.Values.Distinct().ToList();
            var links = await db.Set<Patient>().AsNoTracking().Where(p => heads.Contains(p.Id) && p.MergedIntoPatientId != null)
                .Select(p => new { p.Id, Next = p.MergedIntoPatientId!.Value }).ToDictionaryAsync(p => p.Id, p => p.Next, ct);
            var moved = false;
            foreach (var id in current.Keys.ToList())
            {
                if (links.TryGetValue(current[id], out var next) && visited[id].Add(next))
                {
                    current[id] = next;
                    moved = true;
                }
            }

            if (!moved)
            {
                break;
            }
        }

        return current.Where(c => c.Key != c.Value).ToDictionary(c => c.Key, c => c.Value);
    }

    /// <summary>
    /// Which of these patients' names must show as initials to the user (R-3): those whose record is restricted (VIP)
    /// and not open to the user (no restricted-read permission, no break-the-glass running). A patient merged into another
    /// record is judged by the record kept, whose restriction the merge carries over. Registers that point to a patient
    /// (visitor passes, privacy requests, breaches) use this for the names they show; ids not hidden, or not found, are
    /// not in the answer.
    /// </summary>
    public async Task<IReadOnlySet<Guid>> HiddenNamesAsync(IEnumerable<Guid> patientIds, CancellationToken ct)
    {
        var restricted = await RestrictedAsync(await StandingsAsync(patientIds, ct), ct);
        var opened = await OpenedAsync(restricted, ct);
        return restricted.Keys.Where(id => !opened.Contains(id)).ToHashSet();
    }

    /// <summary>
    /// Which of these patients are restricted (VIP) or merged into a restricted record, whoever asks: for text that is kept
    /// and read later by others (an approval's details), which must not carry the name (see <see cref="PatientNames.Restricted"/>).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> RestrictedPatientsAsync(IEnumerable<Guid> patientIds, CancellationToken ct) =>
        (await RestrictedAsync(await StandingsAsync(patientIds, ct), ct)).Keys.ToHashSet();

    /// <summary>What the guard reads of a patient: its own restriction (VIP), the record it was merged into, its categories.</summary>
    private sealed record Standing(Guid Id, bool IsVip, Guid? MergedInto, SensitiveCategory Categories);

    /// <summary>The <see cref="Standing"/> of each of these patients that is found.</summary>
    private async Task<List<Standing>> StandingsAsync(IEnumerable<Guid> patientIds, CancellationToken ct)
    {
        var ids = patientIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.Set<Patient>().AsNoTracking().Where(p => ids.Contains(p.Id))
                .Select(p => new Standing(p.Id, p.IsVip, p.MergedIntoPatientId, p.SensitiveCategories)).ToListAsync(ct);
    }

    /// <summary>
    /// Which of these patients are restricted: the one place that decides it, for every check and list of the guard. A
    /// patient is restricted when its own record is (VIP), or when the record it was merged into is, following the merge
    /// chain to the record kept (<see cref="RecordsKeptAsync"/>): a module may keep a duplicate's records under its id after
    /// the merge (Diagnostics keeps its tubes, results and reports so), and the record kept takes the duplicate's restriction
    /// (<see cref="MergeCarryOver"/>) or may be restricted later. Each restricted patient comes with its record kept (itself
    /// when it was not merged), on which break-the-glass opens it too (<see cref="OpenedAsync"/>). Patients not restricted
    /// are not in the answer.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> RestrictedAsync(IReadOnlyCollection<Standing> patients, CancellationToken ct)
    {
        var merged = patients.Where(p => p.MergedInto is not null).Select(p => p.Id).ToList();
        var keptOf = merged.Count == 0 ? new Dictionary<Guid, Guid>() : await RecordsKeptAsync(merged, ct);
        var kept = keptOf.Values.Distinct().ToList();
        var restrictedKept = kept.Count == 0
            ? new HashSet<Guid>()
            : (await db.Set<Patient>().AsNoTracking().Where(p => kept.Contains(p.Id) && p.IsVip).Select(p => p.Id).ToListAsync(ct)).ToHashSet();

        var restricted = new Dictionary<Guid, Guid>();
        foreach (var patient in patients)
        {
            var recordKept = keptOf.GetValueOrDefault(patient.Id, patient.Id);
            if (patient.IsVip || restrictedKept.Contains(recordKept))
            {
                restricted[patient.Id] = recordKept;
            }
        }

        return restricted;
    }

    /// <summary>
    /// Which of these closed patients the user may open: all of them with the restricted-read permission, otherwise those
    /// with break-the-glass running on the patient or on the record given with it (its record kept, for a restricted one:
    /// <see cref="RestrictedAsync"/>). None when nobody is signed in.
    /// </summary>
    private async Task<HashSet<Guid>> OpenedAsync(IReadOnlyDictionary<Guid, Guid> closed, CancellationToken ct)
    {
        if (closed.Count == 0 || currentUser.UserId is not { } userId)
        {
            return new HashSet<Guid>();
        }

        if (await permissions.HasPermissionAsync(userId, PatientsPermissions.ReadRestricted, ct))
        {
            return closed.Keys.ToHashSet();
        }

        var now = time.GetUtcNow();
        var records = closed.Keys.Concat(closed.Values).Distinct().ToList();
        var granted = (await db.Set<BreakGlassAccess>().AsNoTracking().Where(g => g.UserId == userId && g.ExpiresAt > now && records.Contains(g.PatientId))
            .Select(g => g.PatientId).ToListAsync(ct)).ToHashSet();
        return closed.Where(r => granted.Contains(r.Key) || granted.Contains(r.Value)).Select(r => r.Key).ToHashSet();
    }

    /// <summary>
    /// Puts the record in the categories of a diagnosis (<see cref="SensitiveCategories.FromIcd"/>), as the diagnosis is
    /// recorded; nothing for an ordinary one. The change is saved with the caller's unit of work and audited.
    /// </summary>
    public async Task FlagFromDiagnosisAsync(Guid patientId, string? icdCode, CancellationToken ct)
    {
        var category = SensitiveCategories.FromIcd(icdCode);
        if (category != SensitiveCategory.None)
        {
            await FlagAsync(patientId, category, $"a diagnosis ({icdCode!.Trim().ToUpperInvariant()})", ct);
        }
    }

    /// <summary>
    /// Puts the record in <paramref name="category"/> because of <paramref name="source"/> ("an MTP case"), if it is not
    /// already. The change is saved with the caller's unit of work and audited.
    /// </summary>
    public async Task FlagAsync(Guid patientId, SensitiveCategory category, string source, CancellationToken ct)
    {
        var patient = await db.Set<Patient>().FirstOrDefaultAsync(p => p.Id == patientId, ct);
        if (patient is null || patient.SensitiveCategories.HasFlag(category))
        {
            return;
        }

        patient.SensitiveCategories |= category;
        audit.Add(new AuditEntry(AuditCategories.Security, "patient.sensitive_flagged",
            $"Record put in the {SensitiveCategories.Describe(category)} category by {source}")
        {
            PatientId = patientId,
            EntityType = nameof(Patient),
            EntityId = patientId.ToString(),
        });
    }

    private async Task<bool> HoldsCategoriesAsync(Guid userId, SensitiveCategory categories, CancellationToken ct)
    {
        foreach (var (category, permission) in CategoryPermissions)
        {
            if (categories.HasFlag(category) && !await permissions.HasPermissionAsync(userId, permission, ct))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The permission that opens a record in each sensitive category (R-4), also read by the OT register.</summary>
    public static IReadOnlyList<(SensitiveCategory Category, string Permission)> CategoryPermissions { get; } =
    [
        (SensitiveCategory.Hiv, PatientsPermissions.SensitiveHiv),
        (SensitiveCategory.MentalHealth, PatientsPermissions.SensitiveMentalHealth),
        (SensitiveCategory.Mtp, PatientsPermissions.SensitiveMtp),
        (SensitiveCategory.SexualViolence, PatientsPermissions.SensitiveSexualViolence),
    ];

    public async Task<Result<BreakGlassGrant>> BreakGlassAsync(Guid patientId, string reason, CancellationToken ct)
    {
        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => new { p.Id, p.Uhid, p.IsVip }).FirstOrDefaultAsync(ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var now = time.GetUtcNow();
        var expires = now + GrantDuration;

        // The grant and its audit entry are saved together: no emergency access without the record of it.
        db.Add(new BreakGlassAccess { PatientId = patientId, UserId = userId, GrantedAt = now, ExpiresAt = expires });
        audit.Add(new AuditEntry(AuditCategories.Security, "patient.break_glass", reason)
        {
            PatientId = patientId,
            EntityType = nameof(Patient),
            EntityId = patientId.ToString(),
            Severity = AuditSeverity.Critical,
        });
        await db.SaveChangesAsync(ct);

        await notifications.NotifyPermissionHoldersAsync(
            PlatformPermissions.AuditRead,
            currentUser.FacilityId,
            "Emergency access to a restricted record",
            $"{currentUser.DisplayName} opened restricted record {patient.Uhid}. Reason: {reason}",
            $"/admin/audit?patientId={patientId}",
            "security",
            "critical",
            ct);

        return new BreakGlassGrant(patientId, expires);
    }

    /// <summary>
    /// Which of these restricted records the user may open: all of them with the restricted-read permission, otherwise
    /// those with emergency access still running. Lists show the others' names only as initials (R-3).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> OpenableAsync(IReadOnlyCollection<Guid> restrictedIds, CancellationToken ct)
    {
        if (restrictedIds.Count == 0 || currentUser.UserId is not { } userId)
        {
            return new HashSet<Guid>();
        }

        if (await permissions.HasPermissionAsync(userId, PatientsPermissions.ReadRestricted, ct))
        {
            return restrictedIds.ToHashSet();
        }

        var now = time.GetUtcNow();
        return (await db.Set<BreakGlassAccess>().Where(g => g.UserId == userId && g.ExpiresAt > now && restrictedIds.Contains(g.PatientId))
            .Select(g => g.PatientId).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>
    /// Which of these patients' clinical records the user may not open now, and why: a restricted (VIP) record, or one
    /// merged into a restricted record (<see cref="ChartWithholding.Restricted"/>), or one in a sensitive category the user
    /// does not hold every permission of (<see cref="ChartWithholding.Confidential"/>, R-4). A record the user may open, or
    /// opened by break-the-glass that is still running, is not listed. Work lists (the doctor's worklist, the ward round)
    /// use it to leave out the clinical text of the records listed, as the chart would refuse to show it.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, ChartWithholding>> WithheldChartsAsync(IReadOnlyCollection<Guid> patientIds, CancellationToken ct)
    {
        if (patientIds.Count == 0)
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        var guarded = await db.Set<Patient>().AsNoTracking()
            .Where(p => patientIds.Contains(p.Id) && (p.IsVip || p.MergedIntoPatientId != null || p.SensitiveCategories != SensitiveCategory.None))
            .Select(p => new Standing(p.Id, p.IsVip, p.MergedIntoPatientId, p.SensitiveCategories))
            .ToListAsync(ct);
        if (guarded.Count == 0)
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        // As the chart has it: the restricted-read permission opens both; break-the-glass opens a restricted record when it
        // runs on the record or on its record kept, and one in a sensitive category when it runs on the record.
        var restricted = await RestrictedAsync(guarded, ct);
        var closed = guarded.Where(p => restricted.ContainsKey(p.Id) || p.Categories != SensitiveCategory.None).ToList();
        var opened = await OpenedAsync(closed.ToDictionary(p => p.Id, p => restricted.GetValueOrDefault(p.Id, p.Id)), ct);
        if (opened.Count == closed.Count)
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        var held = SensitiveCategory.None;
        if (currentUser.UserId is { } userId)
        {
            foreach (var (category, permission) in CategoryPermissions)
            {
                if (await permissions.HasPermissionAsync(userId, permission, ct))
                {
                    held |= category;
                }
            }
        }

        return closed
            .Where(p => !opened.Contains(p.Id) && (restricted.ContainsKey(p.Id) || (p.Categories & ~held) != SensitiveCategory.None))
            .ToDictionary(p => p.Id, p => restricted.ContainsKey(p.Id) ? ChartWithholding.Restricted : ChartWithholding.Confidential);
    }

    /// <summary>
    /// Refuses the patient unless the user may open it (<see cref="OpenedAsync"/>): with the restricted-read permission, or
    /// break-the-glass running on the patient or on <paramref name="recordKept"/>.
    /// </summary>
    private async Task<Result> CheckRestrictedAsync(Guid patientId, Guid recordKept, CancellationToken ct)
    {
        if (currentUser.UserId is null)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        if ((await OpenedAsync(new Dictionary<Guid, Guid> { [patientId] = recordKept }, ct)).Contains(patientId))
        {
            return Result.Success();
        }

        return new Error("patient.restricted", ChartRefusal, ErrorType.Forbidden)
        {
            Data = new { breakGlassAvailable = true },
        };
    }
}

/// <summary>Why a work list leaves out a patient's clinical text (<see cref="PatientAccessGuard.WithheldChartsAsync"/>).</summary>
public enum ChartWithholding
{
    /// <summary>A restricted (VIP) record: the name is withheld too ("Restricted patient").</summary>
    Restricted = 0,

    /// <summary>
    /// A record in a sensitive category (HIV, mental health, MTP, sexual violence) the user does not hold: the name, the
    /// bed and the UHID stay, as on the bed board, so the patient is still found and served; the clinical text goes.
    /// </summary>
    Confidential,
}

/// <summary>
/// Links a patient-portal sign-in (mobile OTP) to the earliest active patient record with that mobile number whose number
/// is verified (<see cref="VerifiedNumbers"/>): the account takes that patient's name, which an unverified record must not
/// give to whoever holds the number (ASVS V6.6.1). A record confirmed in the portal later gives it then
/// (<see cref="PortalRecordConfirmationService"/>).
/// </summary>
internal sealed class PortalAccountResolver(HospitalDbContext db) : IPortalAccountResolver
{
    /// <summary>
    /// The patient a portal account on <paramref name="phoneE164"/> belongs to: the earliest registered active record with
    /// the number verified, and of two registered at the same moment (paper registrations from downtime keep the paper form's
    /// time, so a family's records can tie), the one with the lower UHID, then id: the same record on every sign-in, so the
    /// account's name and patient do not change between them.
    /// </summary>
    public async Task<PortalAccount?> ResolveAsync(string phoneE164, CancellationToken cancellationToken)
    {
        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Phone == phoneE164 && p.IsActive && p.MergedIntoPatientId == null)
            .Where(VerifiedNumbers.Verified)
            .OrderBy(p => p.RegisteredAt)
            .ThenBy(p => p.Uhid)
            .ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.FullName })
            .FirstOrDefaultAsync(cancellationToken);
        return patient is null ? null : new PortalAccount(patient.Id, patient.FullName);
    }
}

/// <summary>The free-text preferred language on a patient's record, for the text HC360 writes for them (PP-06).</summary>
internal sealed class PatientLanguageSource(HospitalDbContext db) : IPatientLanguageSource
{
    public Task<string?> PreferredLanguageAsync(Guid patientId, CancellationToken cancellationToken) =>
        db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => p.PreferredLanguage).FirstOrDefaultAsync(cancellationToken);
}
