using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>A stay's package asked for, and the package it replaces (a change made meanwhile is not overwritten).</summary>
public sealed record StayPackagePayload(Guid AccountId, Guid PackageId, Guid? Replaced);

/// <summary>An OP draft's package asked for, and the package it replaces (a change made meanwhile is not overwritten).</summary>
public sealed record BillPackagePayload(Guid BillId, Guid PackageId, Guid? Replaced);

/// <summary>A stay's package waiting for a second person: the package asked, at its price, and who asked it when.</summary>
public sealed record PendingStayPackage(
    Guid ApprovalId, Guid PackageId, string? PackageCode, string? PackageName, decimal? PackagePrice, string RequestedBy, DateTimeOffset RequestedAt);

/// <summary>
/// The package a stay or an OP bill is billed at (MB-02, IPB-04) is a concession: the services it covers are billed at the
/// package's price, not each at its own. The package's terms were approved by a second person (<see cref="PackageApprovals"/>),
/// but whether this patient's stay or bill is billed at it is the desk's choice, so it is decided by two people
/// (maker-checker), as the plan a stay is billed on is (<see cref="StayPlanApprovals"/>): the desk asks, and someone else
/// who holds <see cref="BillingPermissions.DiscountsApprove"/> makes the change, only over the package it replaces. The
/// approver reads what the services come to now at their own prices, and at the package. Taking a package off, which
/// bills every service at its own price again, is made at once.
/// </summary>
public sealed class PackageChoiceApprovals(HospitalDbContext db, IApprovals approvals)
{
    /// <summary>A stay billed at a package.</summary>
    public const string StayKind = "billing.ip_package";

    /// <summary>An OP bill billed at a package.</summary>
    public const string BillKind = "billing.bill_package";

    private const string NoReason = "No reason given.";

    private const string WhyItWaits =
        "A package bills the services it covers at its own price rather than each at theirs: a concession, which one person does not give alone";

    /// <summary>Asks a second person to bill <paramref name="account"/>'s stay at <paramref name="package"/>.</summary>
    public async Task<Result<ApprovalRequestDto>> AskForStayAsync(IpAccount account, Package package, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(package);

        // The stay's services so far, as its running bill weighs the package against them.
        var services = await db.Set<Charge>().AsNoTracking()
            .Where(c => c.AdmissionId == account.AdmissionId && c.Status != ChargeStatus.Cancelled && c.SourceModule != ChargeService.PackageSource)
            .Select(c => new PackageUsage(c.Id, c.ServiceItemId, c.Category, c.Quantity, c.UnitPrice, c.GrossAmount, c.ServiceDate))
            .ToListAsync(ct);
        var replaced = await PackageNameAsync(account.PackageId, ct);
        List<ApprovalDetail> details =
        [
            new("Admission", account.AdmissionNumber),
            new("Package", Describe(package)),
            new("Replaces", replaced ?? "No package: every service at its own price"),
            .. await EffectAsync(package, services, "The stay's services so far", ct),
            new("Why it waits", WhyItWaits),
        ];
        return await approvals.RequestAsync(
            StayKind,
            new ApprovalSubject(nameof(IpAccount), account.Id, account.Version, account.FacilityId, account.PatientId),
            new StayPackagePayload(account.Id, package.Id, account.PackageId),
            Fit($"Admission {account.AdmissionNumber} billed at package {package.Code} {package.Name} ({Rupees(package.Price)})", 500),
            details,
            string.IsNullOrWhiteSpace(reason) ? NoReason : reason.Trim(),
            ct);
    }

    /// <summary>Asks a second person to bill the OP draft <paramref name="bill"/> at <paramref name="package"/>.</summary>
    public async Task<Result<ApprovalRequestDto>> AskForBillAsync(Bill bill, Package package, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bill);
        ArgumentNullException.ThrowIfNull(package);
        var services = bill.Lines
            .Where(l => l.Category != ServiceCategory.Package)
            .Select(l => new PackageUsage(l.Id, l.ServiceItemId, l.Category, l.Quantity, l.UnitPrice, l.GrossAmount, l.ServiceDate))
            .ToList();
        var visit = bill.VisitId is { } visitId
            ? await db.Set<Visit>().Where(v => v.Id == visitId).Select(v => v.VisitNumber).FirstOrDefaultAsync(ct)
            : null;
        var replaced = await PackageNameAsync(bill.PackageId, ct);
        List<ApprovalDetail> details =
        [
            new("Bill", visit is null ? "Draft out-patient bill" : $"Draft out-patient bill of visit {visit}"),
            new("Package", Describe(package)),
            new("Replaces", replaced ?? "No package: every service at its own price"),
            .. await EffectAsync(package, services, "The bill's services", ct),
            new("Why it waits", WhyItWaits),
        ];
        return await approvals.RequestAsync(
            BillKind,
            new ApprovalSubject(nameof(Bill), bill.Id, bill.Version, bill.FacilityId, bill.PatientId),
            new BillPackagePayload(bill.Id, package.Id, bill.PackageId),
            Fit($"{(visit is null ? "Draft out-patient bill" : $"Visit {visit}'s draft bill")} billed at package {package.Code} {package.Name} ({Rupees(package.Price)})", 500),
            details,
            string.IsNullOrWhiteSpace(reason) ? NoReason : reason.Trim(),
            ct);
    }

    /// <summary>Whether a package of the kind waits for a second person on the record (a stay's account, or a bill).</summary>
    public async Task<bool> WaitingAsync(string kind, string subjectType, Guid subjectId, CancellationToken ct) =>
        (await approvals.WaitingSinceAsync(kind, subjectType, [subjectId], ct)).ContainsKey(subjectId);

    /// <summary>The package asked for the stay and waiting for a second person, if any (the newest, when the request lapsed and was asked again).</summary>
    public async Task<PendingStayPackage?> PendingForStayAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var request = await db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => r.Kind == StayKind && r.SubjectType == nameof(IpAccount) && r.SubjectId == accountId && r.Status == ApprovalStatus.Pending && r.ExpiresAt > now)
            .OrderByDescending(r => r.RequestedAt)
            .FirstOrDefaultAsync(ct);
        if (request is null)
        {
            return null;
        }

        var asked = ApprovalPayload.Read<StayPackagePayload>(request.Payload);
        var package = await db.Set<Package>().AsNoTracking().Where(p => p.Id == asked.PackageId)
            .Select(p => new { p.Code, p.Name, p.Price })
            .FirstOrDefaultAsync(ct);
        return new PendingStayPackage(request.Id, asked.PackageId, package?.Code, package?.Name, package?.Price, request.RequestedByName, request.RequestedAt);
    }

    /// <summary>The package as the approver reads it: its code and name, and its price.</summary>
    private static string Describe(Package package) => $"{package.Code} {package.Name}, {Rupees(package.Price)}";

    /// <summary>What the services come to at their own prices, and at the package (its price and what it does not cover).</summary>
    private async Task<IEnumerable<ApprovalDetail>> EffectAsync(Package package, IReadOnlyList<PackageUsage> services, string what, CancellationToken ct)
    {
        var inclusions = await db.Set<PackageInclusion>().AsNoTracking().Where(i => i.PackageId == package.Id).ToListAsync(ct);
        var rules = inclusions.Select(i => new PackageRule(i.ServiceItemId, i.Category, i.MaxQuantity, i.MaxAmount)).ToList();
        var outcome = PackageCalculator.Allocate(package.Price, rules, services);
        var beyond = outcome.Actuals - outcome.Covered;
        var onPackage = Money.Round(outcome.PackagePrice + beyond);
        return
        [
            new(what, $"{services.Count} service(s): {Rupees(outcome.Actuals)} at their own prices"),
            new("At the package", $"{Rupees(onPackage)}: the package's {Rupees(outcome.PackagePrice)} and {Rupees(beyond)} it does not cover, "
                                  + $"{StayPlanApprovals.Difference(onPackage, outcome.Actuals)} against their own prices"),
        ];
    }

    private async Task<string?> PackageNameAsync(Guid? packageId, CancellationToken ct) =>
        packageId is { } id
            ? await db.Set<Package>().AsNoTracking().Where(p => p.Id == id).Select(p => p.Code + " " + p.Name).FirstOrDefaultAsync(ct)
            : null;

    private static string Rupees(decimal amount) => "₹" + Money.FormatInr(amount);

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>A stay billed at a package: the billing desk asks, another who may approve discounts decides (maker-checker).</summary>
internal sealed class StayPackageApproval(IpBillingService ip) : IApprovalAction
{
    public string Kind => PackageChoiceApprovals.StayKind;

    public string Title => "Stay billed at a package";

    public string ApprovePermission => BillingPermissions.DiscountsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => ip.PackageApprovedAsync(request, ct);
}

/// <summary>An OP bill billed at a package: the billing desk asks, another who may approve discounts decides (maker-checker).</summary>
internal sealed class BillPackageApproval(BillService bills) : IApprovalAction
{
    public string Kind => PackageChoiceApprovals.BillKind;

    public string Title => "Bill billed at a package";

    public string ApprovePermission => BillingPermissions.DiscountsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => bills.PackageApprovedAsync(request, ct);
}
