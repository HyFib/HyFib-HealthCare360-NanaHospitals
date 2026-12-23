using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// Medical camps and the medicines given free at them (<see cref="MedicalCamp"/>, <see cref="CampIssue"/>). An issue takes
/// stock out of a pharmacy store as an issue (<see cref="StockMovementType.Issue"/>, module <see cref="PharmacyStockReferences.CampIssue"/>),
/// earliest expiry first with the pharmacy's expiry order kept (PH-01), and makes no bill, sale, charge or invoice: the goods
/// leave at cost. What comes back unused goes into the batch it left (<see cref="PharmacyStockReferences.CampReturn"/>) while the
/// camp is open. A medicine kept in a statutory register is not issued to a camp (<see cref="CampMedicines.Refusal"/>).
/// The people seen at a camp are <see cref="CampVisitorService"/>'s.
/// </summary>
public sealed class MedicalCampService(
    HospitalDbContext db,
    INumberSeries numbers,
    StockService stock,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time,
    ISettingsService settings)
{
    public async Task<Result<PharmacyDocumentCreated>> PlanAsync(SaveMedicalCampRequest request, CancellationToken ct)
    {
        var store = await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId, ct);
        if (store.IsFailure)
        {
            return store.Error!;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var camp = MedicalCamp.Plan(
            await numbers.NextAsync(PharmacyNumberSeries.MedicalCamp, store.Value.FacilityId, ct),
            request.Name, request.CampDate, request.Place, request.Organiser, request.DoctorName, store.Value.Id, request.PeopleSeen, request.Notes);
        camp.FacilityId = store.Value.FacilityId;
        db.Add(camp);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new PharmacyDocumentCreated(camp.Id, camp.Number);
    }

    public async Task<Result> UpdateAsync(Guid campId, SaveMedicalCampRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        if (request.StoreId != camp.StoreId && await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId, ct) is { IsFailure: true } store)
        {
            return store.Error!;
        }

        if (request.Version is { } version)
        {
            db.SetExpectedVersion(camp, version);
        }

        var updated = camp.Update(request.Name, request.CampDate, request.Place, request.Organiser, request.DoctorName, request.StoreId, request.PeopleSeen, request.Notes);
        if (updated.IsFailure)
        {
            return updated;
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> CloseAsync(Guid campId, CloseMedicalCampRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        // Under the camp's lock, so nobody is recorded between the count of the people and the close.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CampVisitorService.LockCampAsync(db, campId, ct);
        db.SetExpectedVersion(camp, request.Version);
        var recorded = await CampVisitorService.CountAsync(db, campId, ct);
        var closed = camp.Close(request.PeopleSeen, recorded, currentUser.UserId, time.GetUtcNow());
        if (closed.IsFailure)
        {
            return closed;
        }

        var given = await GivenAsync(campId, ct);
        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.camp_closed",
            $"Camp {camp.Number} ({camp.Name}, {camp.Place}, {camp.CampDate:dd-MM-yyyy}) closed: medicines worth {given.Cost:0.00} at cost given free of cost.")
        {
            EntityType = nameof(MedicalCamp),
            EntityId = camp.Id.ToString(),
            Details = new { camp.Number, camp.PeopleSeen, recorded, given.Cost, given.Mrp },
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    public async Task<Result> CancelAsync(Guid campId, CancelMedicalCampRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CampVisitorService.LockCampAsync(db, campId, ct);
        db.SetExpectedVersion(camp, request.Version);
        var outstanding = await db.Set<CampIssueLine>()
            .Where(l => db.Set<CampIssue>().Any(i => i.Id == l.CampIssueId && i.CampId == campId))
            .SumAsync(l => (decimal?)(l.Quantity - l.ReturnedQuantity), ct) ?? 0m;
        var cancelled = camp.Cancel(request.Reason, outstanding, await CampVisitorService.CountAsync(db, campId, ct), currentUser.UserId, time.GetUtcNow());
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.camp_cancelled", $"Camp {camp.Number} ({camp.Name}) cancelled: {camp.CancelReason}")
        {
            EntityType = nameof(MedicalCamp),
            EntityId = camp.Id.ToString(),
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Sends medicines to an open camp, free of cost: FEFO picks the batches (a batch named goes out of expiry order only with
    /// the pharmacist's reason, audited), each line keeps the batch's cost, MRP and the item's GST rate, and nothing is billed.
    /// What the store lacks is reported back as a shortfall; the rest goes.
    /// </summary>
    public async Task<Result<CampIssueCreated>> IssueAsync(Guid campId, CampIssueRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        var open = camp.EnsureOpen();
        if (open.IsFailure)
        {
            return open.Error!;
        }

        var store = await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId ?? camp.StoreId, ct);
        if (store.IsFailure)
        {
            return store.Error!;
        }

        var items = await InventoryQueries.ItemSummariesAsync(db, request.Lines.Select(l => l.ItemId), ct);
        foreach (var input in request.Lines)
        {
            if (!items.TryGetValue(input.ItemId, out var item))
            {
                return Error.Field("lines", "One of the medicines is unknown.");
            }

            if (CampMedicines.Refusal(item.Name, item.Schedule, item.IsControlled) is { } refusal)
            {
                return refusal;
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var touched = camp.RecordMovement(now);
        if (touched.IsFailure)
        {
            return touched.Error!;
        }

        var issue = new CampIssue
        {
            FacilityId = camp.FacilityId,
            Number = await numbers.NextAsync(PharmacyNumberSeries.CampIssue, camp.FacilityId, ct),
            CampId = camp.Id,
            StoreId = store.Value.Id,
            IssuedAt = now,
            IssuedByUserId = currentUser.UserId,
            Remarks = string.IsNullOrWhiteSpace(request.Remarks) ? null : request.Remarks.Trim(),
            SellerGstin = (await PharmacyGstRegistrations.SellerOnAsync(settings, camp.FacilityId, HospitalClock.ToLocalDate(now), ct))?.Gstin,
        };
        var reference = new StockReference(PharmacyStockReferences.CampIssue, issue.Id, issue.Number, Fit($"Free of cost to camp {camp.Number}, {camp.Name}, {camp.Place}", 300));
        var demands = request.Lines.Select(l => new StockDemand(l.ItemId, l.Quantity, l.BatchId, LineId: l.ItemId, LaterBatchReason: l.LaterBatchReason)).ToList();
        var issued = await stock.IssueAsync(new StockIssueRequest(store.Value.Id, StockMovementType.Issue, reference, demands, AllowPartial: true, KeepExpiryOrder: true), ct);
        if (issued.IsFailure)
        {
            return issued.Error!;
        }

        if (issued.Value.Movements.Count == 0)
        {
            return Error.Rule("stock.insufficient", $"Nothing chosen is in stock at {store.Value.Name}: nothing was issued to the camp.");
        }

        foreach (var moved in issued.Value.Movements)
        {
            var item = items[moved.ItemId];
            issue.Lines.Add(new CampIssueLine
            {
                CampIssueId = issue.Id,
                ItemId = moved.ItemId,
                ItemName = moved.ItemName,
                HsnCode = item.HsnCode,
                BatchId = moved.BatchId,
                BatchNumber = moved.BatchNumber,
                ExpiryDate = moved.ExpiryDate,
                Quantity = moved.Quantity,
                UnitCost = moved.UnitCost,
                UnitMrp = moved.Mrp,

                // The rate in the item master on the day, as the counter would charge it: the GST paid on what is given away.
                GstRate = item.GstRate,
            });
        }

        db.Add(issue);
        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        return new CampIssueCreated(issue.Id, issue.Number, issue.CostValue, issue.Lines.Count == 0 ? [] : issued.Value.Shortfalls);
    }

    /// <summary>Takes back medicines that came home from an open camp unused, into the batches they left.</summary>
    public async Task<Result> ReturnAsync(Guid campId, Guid issueId, CampReturnRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        var issue = await db.Set<CampIssue>().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == issueId && i.CampId == campId, ct);
        if (issue is null)
        {
            return Error.NotFound(nameof(CampIssue), issueId);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var touched = camp.RecordMovement(now);
        if (touched.IsFailure)
        {
            return touched;
        }

        // Every item's lock first, in the one order StockService takes them in, so a return of several medicines cannot
        // deadlock with an issue of the same medicines in the other order.
        var returning = request.Lines.Select(l => l.CampIssueLineId).ToHashSet();
        await stock.LockAsync(issue.Lines.Where(l => returning.Contains(l.Id)).Select(l => (issue.StoreId, l.ItemId)), ct);

        var reason = request.Reason.Trim();
        var reference = new StockReference(PharmacyStockReferences.CampReturn, issue.Id, issue.Number, Fit($"Back unused from camp {camp.Number}: {reason}", 300));
        foreach (var input in request.Lines)
        {
            var line = issue.Lines.FirstOrDefault(l => l.Id == input.CampIssueLineId);
            if (line is null)
            {
                return Error.NotFound(nameof(CampIssueLine), input.CampIssueLineId);
            }

            var returned = issue.ReturnLine(line.Id, input.Quantity, now);
            if (returned.IsFailure)
            {
                return returned;
            }

            var moved = await stock.ReturnToBatchAsync(line.BatchId, input.Quantity, StockMovementType.Return, reference, null, ct);
            if (moved.IsFailure)
            {
                return moved.Error!;
            }
        }

        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>What is still at the camp, at cost and at MRP.</summary>
    private async Task<(decimal Cost, decimal Mrp)> GivenAsync(Guid campId, CancellationToken ct)
    {
        var lines = await db.Set<CampIssueLine>().AsNoTracking()
            .Where(l => db.Set<CampIssue>().Any(i => i.Id == l.CampIssueId && i.CampId == campId))
            .ToListAsync(ct);
        return (lines.Sum(l => l.CostValue), lines.Sum(l => l.MrpValue));
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
