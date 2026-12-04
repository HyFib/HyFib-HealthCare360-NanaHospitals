using System.Text.Json;
using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HyFib.HealthCare360.Platform.Numbering;

/// <summary>
/// One number series as the administrator sees it: for the signed-in user's facility, or shared by all facilities
/// (<see cref="Scope"/> "facility" or "global"). A series nobody has used or changed yet shows its defaults.
/// </summary>
/// <param name="LastNumber">The running number last issued in the current period (this year, this month…); 0 if none.</param>
/// <param name="NextExample">The number the next allocation would make now.</param>
/// <param name="FacilityCode">What {FAC} stands for in this series' numbers.</param>
/// <param name="IsCustomised">The format or the reset differs from the default.</param>
/// <param name="FirstNumber">The lowest running number the series issues (<see cref="NumberSeriesDefinition.FirstNumber"/>).</param>
public sealed record NumberSeriesItem(
    string Key,
    string Name,
    string Area,
    string Scope,
    string Format,
    NumberResetPolicy ResetPolicy,
    long LastNumber,
    string NextExample,
    string? FacilityCode,
    bool IsCustomised,
    bool IsLocked,
    string? LockedReason,
    int MaxLength,
    string DefaultFormat,
    NumberResetPolicy DefaultResetPolicy,
    bool GstDocument = false,
    string? FacilityCodeReason = null,
    long FirstNumber = 1);

/// <summary>
/// Every series, by area then name, with what the format rules need to know about the hospital: how many facilities it
/// has (more than one: per-facility numbers need {FAC}) and its longest facility code (for the length of numbers).
/// </summary>
public sealed record NumberSeriesList(int FacilityCount, int LongestFacilityCode, IReadOnlyList<NumberSeriesItem> Series);

/// <summary>
/// A change to one series. <see cref="ExpectedFormat"/> and <see cref="ExpectedResetPolicy"/> are the values the
/// administrator started from: if someone else changed them meanwhile, the save is refused (409 numbering.changed).
/// </summary>
/// <param name="StartAt">The next number to issue (for example to continue from an older system); null keeps counting.</param>
public sealed record SaveNumberSeriesRequest(
    string Format,
    NumberResetPolicy ResetPolicy,
    long? StartAt,
    string ExpectedFormat,
    NumberResetPolicy ExpectedResetPolicy);

public sealed class SaveNumberSeriesRequestValidator : AbstractValidator<SaveNumberSeriesRequest>
{
    public SaveNumberSeriesRequestValidator()
    {
        RuleFor(x => x.Format).Custom((format, context) =>
        {
            foreach (var problem in NumberFormatRules.FormatProblems(format?.Trim()))
            {
                context.AddFailure(problem);
            }
        });
        RuleFor(x => x.ResetPolicy).IsInEnum().WithMessage("Choose when the numbers start again from 1.");
        RuleFor(x => x.StartAt).GreaterThanOrEqualTo(1).WithMessage("Enter a number of 1 or more.");
        RuleFor(x => x.ExpectedFormat).NotNull().MaximumLength(NumberFormatRules.FormatColumnLength);
        RuleFor(x => x.ExpectedResetPolicy).IsInEnum();
    }
}

/// <summary>
/// /api/v1/admin/number-series: the formats of the numbers the hospital issues, which administrators can set before the
/// first number is issued. Changes apply to numbers issued afterwards; numbers already issued never change.
/// </summary>
internal static class NumberSeriesEndpoints
{
    /// <summary>Saves give way to numbers being issued at the same moment; after this many tries the administrator retries.</summary>
    private const int SaveAttempts = 5;

    private static readonly Error FacilityRequired = Error.Rule("facility.required", "Select a facility first.");

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin/number-series").WithTags("Administration").RequirePermission(PlatformPermissions.NumberingManage);

        group.MapGet("/", List);
        group.MapPut("/{key}", Save).WithValidation<SaveNumberSeriesRequest>();
    }

    private static async Task<IResult> List(HospitalDbContext db, NumberSeriesCatalog catalog, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        if (user.FacilityId is not { } facilityId)
        {
            return FacilityRequired.ToProblem();
        }

        var now = NumberFormat.ToHospitalTime(time.GetUtcNow());
        var codes = await db.Set<Facility>().AsNoTracking().Select(f => f.Code).ToListAsync(ct);
        var rows = (await db.Set<NumberSeries>().AsNoTracking()
                .Where(s => s.FacilityId == null || s.FacilityId == facilityId)
                .ToListAsync(ct))
            .ToDictionary(s => (s.Key, s.FacilityId));
        var facilityCode = await NumberSeriesService.FacilityCodeAsync(db, facilityId, ct);
        var sharedCode = await NumberSeriesService.FacilityCodeAsync(db, null, ct);

        var series = catalog.All
            .Where(s => !s.Hidden)
            .Select(s => ToItem(s, rows.GetValueOrDefault((s.Key, s.PerFacility ? facilityId : null)), s.PerFacility ? facilityCode : sharedCode, now))
            .OrderBy(s => s.Area, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return TypedResults.Ok(new NumberSeriesList(codes.Count, LongestCode(codes), series));
    }

    private static async Task<IResult> Save(
        string key,
        SaveNumberSeriesRequest request,
        HospitalDbContext db,
        NumberSeriesCatalog catalog,
        ICurrentUser user,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        if (catalog.Find(key) is not { Hidden: false } series)
        {
            return new Error("numbering.not_found", "There is no such number series.", ErrorType.NotFound).ToProblem();
        }

        Guid? scope = null;
        if (series.PerFacility)
        {
            if (user.FacilityId is not { } facilityId)
            {
                return FacilityRequired.ToProblem();
            }

            scope = facilityId;
        }

        var format = request.Format.Trim();
        for (var attempt = 0; attempt < SaveAttempts; attempt++)
        {
            if (attempt > 0)
            {
                // A retry starts again from the row as it is now: a number may have been issued meanwhile.
                db.ChangeTracker.Clear();
            }

            var now = NumberFormat.ToHospitalTime(time.GetUtcNow());
            var row = await db.Set<NumberSeries>().FirstOrDefaultAsync(s => s.Key == series.Key && s.FacilityId == scope, ct);
            var currentFormat = row?.Format ?? series.DefaultFormat;
            var currentReset = row?.ResetPolicy ?? series.DefaultReset;
            if (!string.Equals(currentFormat, request.ExpectedFormat.Trim(), StringComparison.Ordinal) || currentReset != request.ExpectedResetPolicy)
            {
                return Error.Conflict(
                    "numbering.changed",
                    "Someone else changed this number format while you were editing it. Check the format as it is now and make your change again.").ToProblem();
            }

            var formatChanged = !string.Equals(format, currentFormat, StringComparison.Ordinal);
            var resetChanged = request.ResetPolicy != currentReset;
            if (series.IsLocked && (formatChanged || resetChanged))
            {
                return Error.Rule("numbering.locked", $"{series.LockedReason} Only the next number can be changed.").ToProblem();
            }

            if (!formatChanged && !resetChanged && request.StartAt is null)
            {
                return TypedResults.NoContent();
            }

            var last = row is null ? 0 : NumberFormat.LastIssued(row.CurrentValue, row.CurrentPeriod, currentReset, now);
            var change = new NumberFormatChange
            {
                Series = series,
                Format = format,
                ResetPolicy = request.ResetPolicy,
                StartAt = request.StartAt,
                CurrentFormat = currentFormat,
                CurrentResetPolicy = currentReset,
                LastNumber = last,
            };
            if (formatChanged || resetChanged)
            {
                var codes = await db.Set<Facility>().AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Code, ct);
                var mainCode = await NumberSeriesService.FacilityCodeAsync(db, null, ct);
                change = change with
                {
                    FacilityCount = codes.Count,
                    LongestFacilityCode = LongestCode(codes.Values),
                    FacilityCode = scope is { } facility ? codes.GetValueOrDefault(facility) : mainCode,
                    OtherFormats = await OtherFormatsAsync(db, catalog, series, scope, codes, mainCode, ct),
                };
                if (formatChanged)
                {
                    var (earlierFormats, earlierPolicies) = await HistoryAsync(db, series.Key, scope, currentFormat, ct);
                    change = change with { EarlierFormats = earlierFormats, EarlierResetPolicies = earlierPolicies };
                }
            }

            var errors = NumberFormatRules.Check(change);
            if (errors.Count > 0)
            {
                return Error.Validation("validation", errors.First().Value[0], errors).ToProblem();
            }

            if (row is null)
            {
                // Set up before the first number: the row the first allocation would have created, with this change.
                row = new NumberSeries { Key = series.Key, FacilityId = scope, ResetPolicy = currentReset };
                db.Add(row);
            }

            var counter = NumberFormat.CounterAfterChange(
                new NumberCounter(row.CurrentValue, row.CurrentPeriod), currentReset, request.ResetPolicy, request.StartAt, now);
            row.Format = format;
            row.ResetPolicy = request.ResetPolicy;
            row.CurrentValue = counter.Value;
            row.CurrentPeriod = counter.Period;

            audit.Add(new AuditEntry(AuditCategories.Admin, "numbering.changed", Summary(series, change, formatChanged, resetChanged))
            {
                EntityType = nameof(NumberSeries),
                EntityId = series.Key,
                Details = new
                {
                    series = series.Key,
                    facilityId = scope,
                    from = new { format = currentFormat, resetPolicy = currentReset.ToString(), nextNumber = NumberFormat.NextNumber(last, series.FirstNumber) },
                    to = new { format, resetPolicy = request.ResetPolicy.ToString(), nextNumber = request.StartAt ?? NumberFormat.NextNumber(last, series.FirstNumber) },
                },
                // A new next number leaves a gap in the series, which auditors of bills and receipts ask about.
                Severity = request.StartAt is null ? AuditSeverity.Info : AuditSeverity.Warning,
            });

            try
            {
                await db.SaveChangesAsync(ct);
                return TypedResults.NoContent();
            }
            catch (DbUpdateConcurrencyException)
            {
                // A number was issued between reading the row and saving it: read it again.
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // The first number of the series was issued just now, creating its row: save over that row instead.
            }
        }

        return Error.Conflict("numbering.busy", "Numbers of this kind are being issued right now. Save again in a moment.").ToProblem();
    }

    /// <summary>
    /// The formats the series used at this scope before <paramref name="currentFormat"/>, and every reset policy it had, as
    /// its audited changes say (<c>numbering.changed</c>, whose details keep the format and reset policy changed from and
    /// to). What the audit trail no longer keeps is not known.
    /// </summary>
    private static async Task<(IReadOnlyList<string> Formats, IReadOnlyList<NumberResetPolicy> Policies)> HistoryAsync(
        HospitalDbContext db, string key, Guid? scope, string currentFormat, CancellationToken ct)
    {
        var changes = await db.Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Category == AuditCategories.Admin && e.Action == "numbering.changed" && e.EntityId == key && e.Details != null)
            .Select(e => e.Details!)
            .ToListAsync(ct);
        var formats = new HashSet<string>(StringComparer.Ordinal);
        var policies = new HashSet<NumberResetPolicy>();
        foreach (var details in changes)
        {
            using var json = JsonDocument.Parse(details);
            var root = json.RootElement;
            Guid? facility = root.TryGetProperty("facilityId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var guid) ? guid : null;
            if (facility != scope)
            {
                continue;
            }

            foreach (var side in new[] { "from", "to" })
            {
                if (!root.TryGetProperty(side, out var values) || values.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (values.TryGetProperty("resetPolicy", out var policy) && policy.ValueKind == JsonValueKind.String
                    && Enum.TryParse<NumberResetPolicy>(policy.GetString(), out var parsed))
                {
                    policies.Add(parsed);
                }

                if (side == "from" && values.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String
                    && format.GetString() is { Length: > 0 } text && !string.Equals(text, currentFormat, StringComparison.Ordinal))
                {
                    formats.Add(text);
                }
            }
        }

        return ([.. formats.Order(StringComparer.Ordinal)], [.. policies.Order()]);
    }

    private static NumberSeriesItem ToItem(NumberSeriesDefinition series, NumberSeries? row, string? facilityCode, DateTimeOffset now)
    {
        var format = row?.Format ?? series.DefaultFormat;
        var reset = row?.ResetPolicy ?? series.DefaultReset;
        var last = row is null ? 0 : NumberFormat.LastIssued(row.CurrentValue, row.CurrentPeriod, reset, now);
        return new NumberSeriesItem(
            series.Key,
            series.Name,
            series.Area,
            series.PerFacility ? "facility" : "global",
            format,
            reset,
            last,
            NumberFormat.Render(NumberSeriesService.WithFacilityCode(series, format), NumberFormat.NextNumber(last, series.FirstNumber), facilityCode, now),
            facilityCode,
            IsCustomised: !string.Equals(format, series.DefaultFormat, StringComparison.Ordinal) || reset != series.DefaultReset,
            series.IsLocked,
            series.LockedReason,
            series.MaxLength,
            series.DefaultFormat,
            series.DefaultReset,
            series.GstDocument,
            series.FacilityCodeReason,
            series.FirstNumber);
    }

    /// <summary>
    /// The formats a changed format must differ from: every other series, and this series at the other facilities, as
    /// each facility has them (number columns are unique across facilities), with the facility code their numbers carry
    /// for {FAC}: the facility's own for a per-facility series, the main facility's for a shared one.
    /// </summary>
    private static async Task<IReadOnlyCollection<OtherNumberFormat>> OtherFormatsAsync(
        HospitalDbContext db,
        NumberSeriesCatalog catalog,
        NumberSeriesDefinition series,
        Guid? scope,
        IReadOnlyDictionary<Guid, string> codes,
        string? mainCode,
        CancellationToken ct)
    {
        var stored = (await db.Set<NumberSeries>().AsNoTracking().Select(s => new { s.Key, s.FacilityId, s.Format }).ToListAsync(ct))
            .ToDictionary(s => (s.Key, s.FacilityId), s => s.Format);
        var others = new List<OtherNumberFormat>();
        foreach (var other in catalog.All.Where(d => !d.Hidden))
        {
            var sameSeries = other.Key == series.Key;
            if (sameSeries && !series.PerFacility)
            {
                continue;
            }

            IEnumerable<Guid?> scopes = other.PerFacility
                ? codes.Keys.Where(id => !sameSeries || id != scope).Select(id => (Guid?)id)
                : [null];
            foreach (var otherScope in scopes)
            {
                var format = stored.GetValueOrDefault((other.Key, otherScope)) ?? other.DefaultFormat;
                var code = otherScope is { } facility ? codes[facility] : mainCode;
                others.Add(new OtherNumberFormat(
                    sameSeries ? $"{other.Name} at facility {code}" : other.Name,
                    format,
                    string.Equals(format, other.DefaultFormat, StringComparison.Ordinal),
                    code,
                    sameSeries));
            }
        }

        return others;
    }

    private static int LongestCode(IEnumerable<string> codes) =>
        Math.Min(codes.Select(c => c.Length).DefaultIfEmpty(0).Max(), NumberFormatRules.MaxFacilityCodeLength);

    /// <summary>"OP bill numbers: format {FAC}OB{YY}{SEQ:7} → {FAC}/OP/{YY}/{SEQ:6}, next number 501".</summary>
    private static string Summary(NumberSeriesDefinition series, NumberFormatChange change, bool formatChanged, bool resetChanged)
    {
        var changes = new List<string>();
        if (formatChanged)
        {
            changes.Add($"format {change.CurrentFormat} → {change.Format}");
        }

        if (resetChanged)
        {
            changes.Add($"restarts {RestartWords(change.CurrentResetPolicy)} → {RestartWords(change.ResetPolicy)}");
        }

        if (change.StartAt is { } startAt)
        {
            changes.Add($"next number {startAt}");
        }

        return $"{series.Name} numbers: {string.Join(", ", changes)}";
    }

    private static string RestartWords(NumberResetPolicy policy) => policy switch
    {
        NumberResetPolicy.Yearly => "every year",
        NumberResetPolicy.Monthly => "every month",
        NumberResetPolicy.Daily => "every day",
        _ => "never",
    };
}
