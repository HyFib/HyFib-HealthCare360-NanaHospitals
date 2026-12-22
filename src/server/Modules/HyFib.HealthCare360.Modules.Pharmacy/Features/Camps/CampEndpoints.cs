using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <summary>/api/v1/pharmacy/camps: medical camps and the medicines given free of cost at them.</summary>
internal static class CampEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/pharmacy/camps").WithTags("Pharmacy").RequireFeature(FeatureKeys.Pharmacy);

        group.MapGet("/", List).RequirePermission(PharmacyPermissions.Camps);
        group.MapGet("/{id:guid}", Get).RequirePermission(PharmacyPermissions.Camps);
        group.MapPost("/", async (SaveMedicalCampRequest r, MedicalCampService camps, CancellationToken ct) =>
                (await camps.PlanAsync(r, ct)).ToCreated(d => $"/api/v1/pharmacy/camps/{d.Id}"))
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<SaveMedicalCampRequest>();
        group.MapPut("/{id:guid}", async (Guid id, SaveMedicalCampRequest r, MedicalCampService camps, CancellationToken ct) =>
                (await camps.UpdateAsync(id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<SaveMedicalCampRequest>().RequireVersion();
        group.MapPost("/{id:guid}/close", async (Guid id, CloseMedicalCampRequest r, MedicalCampService camps, CancellationToken ct) =>
                (await camps.CloseAsync(id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<CloseMedicalCampRequest>();
        group.MapPost("/{id:guid}/cancel", async (Guid id, CancelMedicalCampRequest r, MedicalCampService camps, CancellationToken ct) =>
                (await camps.CancelAsync(id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<CancelMedicalCampRequest>();
        group.MapPost("/{id:guid}/issues", async (Guid id, CampIssueRequest r, MedicalCampService camps, CancellationToken ct) =>
                (await camps.IssueAsync(id, r, ct)).ToCreated(d => $"/api/v1/pharmacy/camps/{id}"))
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<CampIssueRequest>();
        group.MapPost("/{id:guid}/issues/{issueId:guid}/returns",
                async (Guid id, Guid issueId, CampReturnRequest r, MedicalCampService camps, CancellationToken ct) =>
                    (await camps.ReturnAsync(id, issueId, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Camps).WithValidation<CampReturnRequest>();
    }

    /// <summary>Camps newest first; open ones only unless asked, by camp day.</summary>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query, MedicalCampStatus? status, DateOnly? from, DateOnly? to, HospitalDbContext db, CancellationToken ct)
    {
        var page = query.ToRequest();
        var camps = db.Set<MedicalCamp>().AsNoTracking();
        if (status is not null)
        {
            camps = camps.Where(c => c.Status == status);
        }

        if (from is not null)
        {
            camps = camps.Where(c => c.CampDate >= from);
        }

        if (to is not null)
        {
            camps = camps.Where(c => c.CampDate <= to);
        }

        if (page.SearchTerm is { } term)
        {
            var upper = term.ToUpperInvariant();
            var like = term.ToLikePattern();
            camps = camps.Where(c => c.Number == upper || EF.Functions.ILike(c.Name, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(c.Place, like, QueryExtensions.LikeEscape));
        }

        var lines = db.Set<CampIssueLine>();
        var issues = db.Set<CampIssue>();
        var visitors = db.Set<CampVisitor>();
        var result = await camps
            .OrderByDescending(c => c.CampDate).ThenByDescending(c => c.Number)
            .Select(c => new MedicalCampListItem(
                c.Id, c.Number, c.Name, c.CampDate, c.Place, c.Organiser, c.DoctorName, c.Status, c.PeopleSeen,
                visitors.Count(v => v.CampId == c.Id && !v.IsEnteredInError),
                issues.Count(i => i.CampId == c.Id),
                lines.Where(l => issues.Any(i => i.Id == l.CampIssueId && i.CampId == c.Id)).Sum(l => (l.Quantity - l.ReturnedQuantity) * l.UnitCost),
                lines.Where(l => issues.Any(i => i.Id == l.CampIssueId && i.CampId == c.Id)).Sum(l => (l.Quantity - l.ReturnedQuantity) * l.UnitMrp)))
            .ToPagedResultAsync(page, ct);
        return TypedResults.Ok(result.Map(c => c with
        {
            PeopleSeen = MedicalCamp.CountSeen(c.PeopleSeen, c.PeopleRecorded),
            CostValue = Money.Round(c.CostValue),
            MrpValue = Money.Round(c.MrpValue),
        }));
    }

    private static async Task<IResult> Get(Guid id, HospitalDbContext db, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), id).ToProblem();
        }

        var issues = await db.Set<CampIssue>().AsNoTracking().Include(i => i.Lines)
            .Where(i => i.CampId == id)
            .OrderBy(i => i.IssuedAt)
            .ToListAsync(ct);
        var recorded = await CampVisitorService.CountAsync(db, id, ct);
        var storeIds = issues.Select(i => i.StoreId).Append(camp.StoreId).Distinct().ToList();
        var stores = await db.Set<Store>().AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var userIds = issues.Select(i => i.IssuedByUserId).Append(camp.ClosedByUserId).OfType<Guid>().Distinct().ToList();
        var users = await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

        var allLines = issues.SelectMany(i => i.Lines).ToList();
        var items = allLines
            .GroupBy(l => l.ItemId)
            .Select(g => new CampItemTotal(
                g.Key, g.First().ItemName, g.Sum(l => l.Quantity), g.Sum(l => l.ReturnedQuantity), g.Sum(l => l.OutstandingQuantity),
                g.Sum(l => l.CostValue), g.Sum(l => l.MrpValue), g.Sum(l => l.InputGst)))
            .OrderBy(t => t.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return TypedResults.Ok(new MedicalCampDetail(
            camp.Id, camp.Number, camp.Name, camp.CampDate, camp.Place, camp.Organiser, camp.DoctorName, camp.StoreId, stores.GetValueOrDefault(camp.StoreId),
            MedicalCamp.CountSeen(camp.PeopleSeen, recorded), camp.PeopleSeen, recorded, camp.Notes, camp.Status, camp.ClosedAt, camp.ClosedByUserId is { } closer ? users.GetValueOrDefault(closer) : null, camp.CancelReason,
            allLines.Sum(l => l.CostValue), allLines.Sum(l => l.MrpValue), allLines.Sum(l => l.InputGst),
            items,
            issues.Select(i => new CampIssueDto(
                i.Id, i.Number, i.StoreId, stores.GetValueOrDefault(i.StoreId), i.IssuedAt, i.IssuedByUserId is { } by ? users.GetValueOrDefault(by) : null, i.Remarks,
                i.SellerGstin, i.CostValue, i.MrpValue,
                i.Lines.OrderBy(l => l.ItemName, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.ExpiryDate)
                    .Select(l => new CampIssueLineDto(
                        l.Id, l.ItemId, l.ItemName, l.BatchNumber, l.ExpiryDate, l.Quantity, l.ReturnedQuantity, l.OutstandingQuantity, l.UnitCost, l.UnitMrp,
                        l.GstRate, l.CostValue, l.MrpValue, l.InputGst))
                    .ToList()))
                .ToList(),
            camp.Version));
    }
}
