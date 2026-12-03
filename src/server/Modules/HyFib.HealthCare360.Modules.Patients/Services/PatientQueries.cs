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
    /// restricted (VIP) record is closed here; sensitive categories close the clinical record (<see cref="EnsureCanOpenChartAsync"/>).
    /// </summary>
    public async Task<Result> EnsureCanOpenAsync(Guid patientId, CancellationToken ct)
    {
        var isVip = await db.Set<Patient>().Where(p => p.Id == patientId).Select(p => (bool?)p.IsVip).FirstOrDefaultAsync(ct);
        return isVip switch
        {
            null => Error.NotFound(nameof(Patient), patientId),
            false => Result.Success(),
            true => await CheckRestrictedAsync(patientId, ct),
        };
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
        var patient = await db.Set<Patient>().Where(p => p.Id == patientId).Select(p => new { p.IsVip, p.SensitiveCategories }).FirstOrDefaultAsync(ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        if (patient.IsVip)
        {
            return await CheckRestrictedAsync(patientId, ct);
        }

        if (patient.SensitiveCategories == SensitiveCategory.None)
        {
            return Result.Success();
        }

        if (currentUser.UserId is { } userId && await HoldsCategoriesAsync(userId, patient.SensitiveCategories, ct))
        {
            return Result.Success();
        }

        var restricted = await CheckRestrictedAsync(patientId, ct);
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
        var restricted = await RestrictedAsync(patientIds, ct);
        var openable = await OpenableAsync([.. restricted.Select(r => r.Judge).Distinct()], ct);
        return restricted.Where(r => !openable.Contains(r.Judge)).Select(r => r.Id).ToHashSet();
    }

    /// <summary>
    /// Which of these patients are restricted (VIP) or merged into a restricted record, whoever asks: for text that is kept
    /// and read later by others (an approval's details), which must not carry the name (see <see cref="PatientNames.Restricted"/>).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> RestrictedPatientsAsync(IEnumerable<Guid> patientIds, CancellationToken ct) =>
        (await RestrictedAsync(patientIds, ct)).Select(r => r.Id).ToHashSet();

    private async Task<List<(Guid Id, Guid Judge)>> RestrictedAsync(IEnumerable<Guid> patientIds, CancellationToken ct)
    {
        var ids = patientIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var keptOf = await RecordsKeptAsync(ids, ct);
        var all = ids.Concat(keptOf.Values).Distinct().ToList();
        var vip = await db.Set<Patient>().AsNoTracking().Where(p => all.Contains(p.Id))
            .Select(p => new { p.Id, p.IsVip }).ToDictionaryAsync(p => p.Id, p => p.IsVip, ct);

        // (the patient, the record that decides: the record kept for a merged one)
        return [.. ids
            .Where(id => vip.GetValueOrDefault(id) || (keptOf.TryGetValue(id, out var k) && vip.GetValueOrDefault(k)))
            .Select(id => (id, keptOf.GetValueOrDefault(id, id)))];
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
    /// Which of these patients' clinical records the user may not open now, and why: a restricted (VIP) record
    /// (<see cref="ChartWithholding.Restricted"/>) or one in a sensitive category the user does not hold every permission of
    /// (<see cref="ChartWithholding.Confidential"/>, R-4). A record the user may open, or opened by break-the-glass that
    /// is still running, is not listed. Work lists (the doctor's worklist, the ward round) use it to leave out the clinical
    /// text of the records listed, as the chart would refuse to show it.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, ChartWithholding>> WithheldChartsAsync(IReadOnlyCollection<Guid> patientIds, CancellationToken ct)
    {
        if (patientIds.Count == 0)
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        var guarded = await db.Set<Patient>().AsNoTracking()
            .Where(p => patientIds.Contains(p.Id) && (p.IsVip || p.SensitiveCategories != SensitiveCategory.None))
            .Select(p => new { p.Id, p.IsVip, p.SensitiveCategories })
            .ToListAsync(ct);
        if (guarded.Count == 0)
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        if (currentUser.UserId is not { } userId)
        {
            return guarded.ToDictionary(p => p.Id, p => p.IsVip ? ChartWithholding.Restricted : ChartWithholding.Confidential);
        }

        // Whoever opens restricted records opens these too (as CheckRestrictedAsync has it).
        if (await permissions.HasPermissionAsync(userId, PatientsPermissions.ReadRestricted, ct))
        {
            return new Dictionary<Guid, ChartWithholding>();
        }

        var held = SensitiveCategory.None;
        foreach (var (category, permission) in CategoryPermissions)
        {
            if (await permissions.HasPermissionAsync(userId, permission, ct))
            {
                held |= category;
            }
        }

        var now = time.GetUtcNow();
        var ids = guarded.Select(p => p.Id).ToList();
        var opened = (await db.Set<BreakGlassAccess>().AsNoTracking().Where(g => g.UserId == userId && g.ExpiresAt > now && ids.Contains(g.PatientId))
            .Select(g => g.PatientId).ToListAsync(ct)).ToHashSet();
        return guarded
            .Where(p => !opened.Contains(p.Id) && (p.IsVip || (p.SensitiveCategories & ~held) != SensitiveCategory.None))
            .ToDictionary(p => p.Id, p => p.IsVip ? ChartWithholding.Restricted : ChartWithholding.Confidential);
    }

    private async Task<Result> CheckRestrictedAsync(Guid patientId, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var now = time.GetUtcNow();
        if (await permissions.HasPermissionAsync(userId, PatientsPermissions.ReadRestricted, ct)
            || await db.Set<BreakGlassAccess>().AnyAsync(g => g.PatientId == patientId && g.UserId == userId && g.ExpiresAt > now, ct))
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
