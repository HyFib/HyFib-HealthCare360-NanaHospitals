using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Payroll;

/// <summary>
/// The PF, ESI, EPS and EDLI rates and ceilings, and each state's minimum wage per staff category, each from an effective date
/// (HR-06, payroll set-up). The values in force today are the defaults (<see cref="StatutoryRateSet.Default"/>) until a
/// notified change is saved from its date; a payroll month uses the values in force for it. Saving is guarded by
/// <see cref="HRPermissions.PayrollApprove"/> and audited with the values. A minimum wage that is lowered, or reaches a
/// payroll not yet approved, waits for a second payroll approver (<see cref="MinimumWageService"/>); the minimum a payslip is
/// compared with is the one of the state on the employee's salary structure (its professional-tax state, as the module keeps
/// state rules).
/// </summary>
internal static class StatutoryRateEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/hr/payroll").WithTags("HR");
        string[] viewers = [HRPermissions.PayrollProcess, HRPermissions.PayrollApprove];

        group.MapGet("/statutory-rates", ListRates).RequireAnyPermission(viewers);
        group.MapPut("/statutory-rates/{effectiveFrom}", SaveRates)
            .RequirePermission(HRPermissions.PayrollApprove).WithValidation<SaveStatutoryRatesRequest>().FirstSaveCreates();
        group.MapGet("/minimum-wages", ListMinimumWages).RequireAnyPermission(viewers);
        group.MapPut("/minimum-wages/{stateCode}/{category}/{effectiveFrom}", SaveMinimumWage)
            .RequirePermission(HRPermissions.PayrollApprove).WithValidation<SaveMinimumWageRequest>().FirstSaveCreates();
    }

    private static async Task<IResult> ListRates(HospitalDbContext db, CancellationToken ct)
    {
        var saved = await db.Set<StatutoryRateSetting>().AsNoTracking().OrderBy(r => r.EffectiveFrom).ToListAsync(ct);
        return TypedResults.Ok(new StatutoryRatesDto(Dto(StatutoryRateSet.Default, null, null), saved.Select(r => Dto(r.ToSet(), r.Notes, r.Version)).ToList()));
    }

    private static async Task<IResult> SaveRates(string effectiveFrom, SaveStatutoryRatesRequest request, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(effectiveFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var from)
            || from.Day != 1)
        {
            return Error.Field("effectiveFrom", "Use the first day of the month the change takes effect, as yyyy-MM-dd.").ToProblem();
        }

        var set = new StatutoryRateSet(from, request.PfWageCeiling, request.PfEmployeeRate, request.PfEmployerRate, request.EsiWageCeiling,
            request.EsiDisabilityWageCeiling, request.EsiEmployeeRate, request.EsiEmployerRate, request.EpsWageCeiling, request.EdliWageCeiling, request.EpsRate);
        if (set.Problem() is { } problem)
        {
            return Error.Rule("statutory_rates.invalid", problem).ToProblem();
        }

        var setting = await db.Set<StatutoryRateSetting>().FirstOrDefaultAsync(r => r.EffectiveFrom == from, ct);
        var before = setting?.ToSet();
        if (setting is null)
        {
            if (request.Version is not null)
            {
                return Error.ConcurrencyConflict.ToProblem();
            }

            setting = new StatutoryRateSetting { EffectiveFrom = from };
            db.Add(setting);
        }
        else
        {
            db.SetExpectedVersion(setting, request.Version);
        }

        setting.PfWageCeiling = set.PfWageCeiling;
        setting.PfEmployeeRate = set.PfEmployeeRate;
        setting.PfEmployerRate = set.PfEmployerRate;
        setting.EsiWageCeiling = set.EsiWageCeiling;
        setting.EsiDisabilityWageCeiling = set.EsiDisabilityWageCeiling;
        setting.EsiEmployeeRate = set.EsiEmployeeRate;
        setting.EsiEmployerRate = set.EsiEmployerRate;
        setting.EpsWageCeiling = set.EpsWageCeiling;
        setting.EdliWageCeiling = set.EdliWageCeiling;
        setting.EpsRate = set.EpsRate;
        setting.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        // A payroll processed for a month these rates now cover (from this date until the next saved change) was worked out
        // with the rates as they stood: it goes back to draft, so it is processed again with these before it can be approved.
        // Every facility's. An approved month keeps the rates it was worked out with (PayrollRun.StatutoryRates).
        var key = (from.Year * 100) + from.Month;
        var next = await db.Set<StatutoryRateSetting>().AsNoTracking().Where(r => r.EffectiveFrom > from)
            .OrderBy(r => r.EffectiveFrom).Select(r => (DateOnly?)r.EffectiveFrom).FirstOrDefaultAsync(ct);
        var nextKey = next is { } until ? (until.Year * 100) + until.Month : int.MaxValue;
        var reprocess = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Status == PayrollRunStatus.Processed && (r.Year * 100) + r.Month >= key && (r.Year * 100) + r.Month < nextKey)
            .ToListAsync(ct);
        var sentBack = reprocess.Count(r => r.NeedsReprocessing());

        audit.Add(new AuditEntry(AuditCategories.Admin, "payroll.statutory_rates_changed",
            $"PF and ESI rates and ceilings from {from:MMM yyyy}: PF ceiling ₹{Money.FormatInr(set.PfWageCeiling)}, ESI ceiling ₹{Money.FormatInr(set.EsiWageCeiling)} (₹{Money.FormatInr(set.EsiDisabilityWageCeiling)} with a disability)")
        {
            EntityType = nameof(StatutoryRateSetting),
            EntityId = from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            Details = new { from = before, to = set, request.Notes, payrollsToProcessAgain = sentBack },
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ListMinimumWages(string? stateCode, HospitalDbContext db, CancellationToken ct)
    {
        var code = string.IsNullOrWhiteSpace(stateCode) ? null : stateCode.Trim().ToUpperInvariant();
        return TypedResults.Ok((await db.Set<MinimumWageSetting>().AsNoTracking().Where(m => code == null || m.StateCode == code)
                .OrderBy(m => m.StateCode).ThenBy(m => m.Category).ThenBy(m => m.EffectiveFrom).ToListAsync(ct))
            .Select(m => new MinimumWageDto(m.StateCode, m.Category, m.EffectiveFrom, m.MonthlyWage, m.Notes, m.Version)).ToList());
    }

    private static async Task<IResult> SaveMinimumWage(string stateCode, StaffCategory category, string effectiveFrom, SaveMinimumWageRequest request, MinimumWageService minimumWages,
        CancellationToken ct)
    {
        var code = stateCode.Trim().ToUpperInvariant();
        if (code.Length is < 2 or > 4 || !code.All(char.IsAsciiLetterUpper))
        {
            return Error.Field("stateCode", "Use the state code, for example TN or KA.").ToProblem();
        }

        if (!DateOnly.TryParseExact(effectiveFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var from)
            || from.Day != 1)
        {
            return Error.Field("effectiveFrom", "Use the first day of the month the change takes effect, as yyyy-MM-dd.").ToProblem();
        }

        // Made at once (204), or asked for a second payroll approver (202, the request): a lowered minimum, or one that reaches a
        // payroll not yet approved.
        var saved = await minimumWages.SaveAsync(new MinimumWagePayload(code, category, from, request.MonthlyWage, request.Notes, request.Version), ct);
        return saved.ToHttpResult(done => done.Approval is { } asked
            ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked)
            : TypedResults.NoContent());
    }

    private static StatutoryRateSetDto Dto(StatutoryRateSet s, string? notes, uint? version) =>
        new(s.EffectiveFrom, s.PfWageCeiling, s.PfEmployeeRate, s.PfEmployerRate, s.EsiWageCeiling, s.EsiDisabilityWageCeiling, s.EsiEmployeeRate, s.EsiEmployerRate,
            s.EpsWageCeiling, s.EdliWageCeiling, s.EpsRate, notes, version);
}

public sealed record StatutoryRateSetDto(
    DateOnly EffectiveFrom, decimal PfWageCeiling, decimal PfEmployeeRate, decimal PfEmployerRate, decimal EsiWageCeiling, decimal EsiDisabilityWageCeiling,
    decimal EsiEmployeeRate, decimal EsiEmployerRate, decimal EpsWageCeiling, decimal EdliWageCeiling, decimal EpsRate, string? Notes, uint? Version);

/// <summary>The defaults in force until a change is saved, and the changes saved, by their effective dates.</summary>
public sealed record StatutoryRatesDto(StatutoryRateSetDto Default, IReadOnlyList<StatutoryRateSetDto> Changes);

/// <summary>
/// The rates and ceilings from the date in the route (the first of a month): rates as fractions (0.12 is 12 %; the EPS rate
/// 0.0833 is 8.33 %). The EPS and EDLI ceilings are the wage ceilings of the ECR. Version: the version of the change as
/// loaded; none on the save that creates it.
/// </summary>
public sealed record SaveStatutoryRatesRequest(
    decimal PfWageCeiling, decimal PfEmployeeRate, decimal PfEmployerRate, decimal EsiWageCeiling, decimal EsiDisabilityWageCeiling, decimal EsiEmployeeRate,
    decimal EsiEmployerRate, decimal EpsWageCeiling, decimal EdliWageCeiling, decimal EpsRate, string? Notes, uint? Version = null);

public sealed record MinimumWageDto(string StateCode, StaffCategory Category, DateOnly EffectiveFrom, decimal MonthlyWage, string? Notes, uint Version);

/// <summary>The state and category's minimum monthly wage from the date in the route; 0 means none from then on.</summary>
public sealed record SaveMinimumWageRequest(decimal MonthlyWage, string? Notes, uint? Version = null);

public sealed class SaveStatutoryRatesRequestValidator : AbstractValidator<SaveStatutoryRatesRequest>
{
    public SaveStatutoryRatesRequestValidator()
    {
        RuleFor(x => x.PfWageCeiling).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.EsiWageCeiling).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.EsiDisabilityWageCeiling).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.EpsWageCeiling).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.EdliWageCeiling).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.EpsRate).InclusiveBetween(0m, 1m);
        RuleFor(x => x.PfEmployeeRate).InclusiveBetween(0m, 1m);
        RuleFor(x => x.PfEmployerRate).InclusiveBetween(0m, 1m);
        RuleFor(x => x.EsiEmployeeRate).InclusiveBetween(0m, 1m);
        RuleFor(x => x.EsiEmployerRate).InclusiveBetween(0m, 1m);
        RuleFor(x => x.Notes).SafeText(500);
    }
}

public sealed class SaveMinimumWageRequestValidator : AbstractValidator<SaveMinimumWageRequest>
{
    public SaveMinimumWageRequestValidator()
    {
        RuleFor(x => x.MonthlyWage).InclusiveBetween(0, 1_000_000);
        RuleFor(x => x.Notes).SafeText(500);
    }
}
