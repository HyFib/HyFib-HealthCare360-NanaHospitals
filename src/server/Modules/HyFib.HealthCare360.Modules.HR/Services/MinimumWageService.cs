using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>A minimum wage as asked for a second person's approval: the state, the category, the date, the amount and the version of the row it replaces.</summary>
public sealed record MinimumWagePayload(string StateCode, StaffCategory Category, DateOnly EffectiveFrom, decimal MonthlyWage, string? Notes, uint? Version);

/// <summary>What saving a minimum wage did: made at once (null), or asked for a second person's approval (the request).</summary>
public sealed record MinimumWageSaved(ApprovalRequestDto? Approval);

/// <summary>
/// The state's minimum monthly wage per staff category, each from an effective date (payroll set-up). A change that lowers a
/// minimum, or takes effect for a month whose payroll is not yet approved, waits for a second person who approves payroll
/// (maker-checker slice 11: <see cref="MinimumWages.ChangeWaits"/>): one approver cannot lower the minimum to get round the
/// exception for pay below it. A raise for a month still to come is made at once. Either way it is audited with the values
/// and, when it waited, both names.
/// </summary>
public sealed class MinimumWageService(HospitalDbContext db, ICurrentUser current, IAuditLogger audit, IApprovals approvals)
{
    public const string Kind = "hr.minimum_wage";

    public async Task<Result<MinimumWageSaved>> SaveAsync(MinimumWagePayload request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.StateCode.Trim().ToUpperInvariant();
        var key = (request.EffectiveFrom.Year * 100) + request.EffectiveFrom.Month;
        var settings = await db.Set<MinimumWageSetting>().AsNoTracking().Where(m => m.StateCode == code && m.Category == request.Category).ToListAsync(ct);
        var before = MinimumWages.InForce(settings, code, request.Category, request.EffectiveFrom.Year, request.EffectiveFrom.Month);
        var open = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .AnyAsync(r => (r.Status == PayrollRunStatus.Draft || r.Status == PayrollRunStatus.Processed) && (r.Year * 100) + r.Month >= key, ct);

        if (!MinimumWages.ChangeWaits(before, request.MonthlyWage, open))
        {
            var applied = await ApplyAsync(request with { StateCode = code }, null, ct);
            if (applied.IsFailure)
            {
                return applied.Error!;
            }

            return new MinimumWageSaved(null);
        }

        if (current.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var why = request.MonthlyWage < (before ?? 0m)
            ? "It lowers the minimum wage."
            : "It takes effect for a month whose payroll is not yet approved.";
        var words = Describe(code, request.Category, request.EffectiveFrom, request.MonthlyWage);
        var asked = await approvals.RequestAsync(
            Kind,
            new ApprovalSubject(nameof(MinimumWageSetting), SubjectId(code, request.Category, request.EffectiveFrom), null, facilityId, null),
            request with { StateCode = code },
            words,
            [
                new("State", code),
                new("Staff category", request.Category.ToString()),
                new("From", request.EffectiveFrom.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)),
                new("Minimum wage", request.MonthlyWage > 0 ? $"₹{Money.FormatInr(request.MonthlyWage)} a month" : "None set from then on"),
                new("Now in force", before is { } now ? $"₹{Money.FormatInr(now)} a month" : "None set"),
                new("Why a second person", why),
            ],
            string.IsNullOrWhiteSpace(request.Notes) ? "Minimum wage change." : request.Notes.Trim(),
            ct);
        return asked.IsSuccess ? new MinimumWageSaved(asked.Value) : asked.Error!;
    }

    /// <summary>Makes the change (at once, or as approved: <paramref name="approval"/> names who asked), and audits it.</summary>
    internal async Task<Result<string>> ApplyAsync(MinimumWagePayload request, ApprovalRequest? approval, CancellationToken ct)
    {
        var setting = await db.Set<MinimumWageSetting>().FirstOrDefaultAsync(
            m => m.StateCode == request.StateCode && m.Category == request.Category && m.EffectiveFrom == request.EffectiveFrom, ct);
        var before = setting?.MonthlyWage;
        if (setting is null)
        {
            if (request.Version is not null)
            {
                return Error.ConcurrencyConflict;
            }

            setting = new MinimumWageSetting { StateCode = request.StateCode, Category = request.Category, EffectiveFrom = request.EffectiveFrom };
            db.Add(setting);
        }
        else
        {
            db.SetExpectedVersion(setting, request.Version);
        }

        setting.MonthlyWage = request.MonthlyWage;
        setting.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        // A payroll processed for the month or later had its payslips checked against the minimum as it stood (held or not):
        // it goes back to draft, so it is processed again against this one before it can be approved. Every facility's.
        var key = (request.EffectiveFrom.Year * 100) + request.EffectiveFrom.Month;
        var reprocess = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Status == PayrollRunStatus.Processed && (r.Year * 100) + r.Month >= key)
            .ToListAsync(ct);
        var sentBack = reprocess.Count(r => r.NeedsReprocessing());
        var words = Describe(request.StateCode, request.Category, request.EffectiveFrom, request.MonthlyWage);
        var approver = current.DisplayName ?? current.UserName ?? "Unknown user";
        audit.Add(new AuditEntry(AuditCategories.Admin, "payroll.minimum_wage_changed",
            approval is null ? words : $"{words} (asked for by {approval.RequestedByName}, approved by {approver})")
        {
            EntityType = nameof(MinimumWageSetting),
            EntityId = $"{request.StateCode}/{request.Category}/{request.EffectiveFrom:yyyy-MM-dd}",
            Details = new
            {
                before,
                after = request.MonthlyWage,
                request.Notes,
                approval = approval?.Id,
                requestedBy = approval?.RequestedBy,
                approvedBy = approval is null ? null : current.UserId,
                payrollsToProcessAgain = sentBack,
            },
            Severity = AuditSeverity.Warning,
        });
        if (approval is not null)
        {
            // The approval's transaction commits it; a direct save commits here.
            return words;
        }

        await db.SaveChangesAsync(ct);
        return words;
    }

    private static string Describe(string state, StaffCategory category, DateOnly from, decimal wage) =>
        $"Minimum wage for {category} staff in {state} from {from:MMM yyyy}: {(wage > 0 ? $"₹{Money.FormatInr(wage)} a month" : "none set")}";

    /// <summary>One id for one state, category and date, so a second request for the same row is refused while the first waits.</summary>
    private static Guid SubjectId(string state, StaffCategory category, DateOnly from) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"minimum-wage/{state}/{category}/{from:yyyy-MM-dd}"))[..16]);
}

/// <summary>A change to a minimum wage that lowers it, or reaches a payroll not yet approved: one asks, another who approves payroll decides.</summary>
internal sealed class MinimumWageApproval(MinimumWageService minimumWages) : IApprovalAction
{
    public string Kind => MinimumWageService.Kind;

    public string Title => "Minimum wage change";

    public string ApprovePermission => HRPermissions.PayrollApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) =>
        minimumWages.ApplyAsync(ApprovalPayload.Read<MinimumWagePayload>(request.Payload), request, ct);
}
