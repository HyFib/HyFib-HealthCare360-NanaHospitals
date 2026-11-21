using System.Globalization;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// A batch held by a cold-chain excursion asked to be released as usable: the hold, the batch and the evidence given, and the
/// excursion as it was when asked (its lowest and highest reading, and how many readings were out of range).
/// </summary>
public sealed record ColdChainReleasePayload(
    Guid HoldId, Guid BatchId, string Evidence, decimal LowestCelsius, decimal HighestCelsius, int ReadingsOutOfRange);

/// <summary>
/// A batch an excursion held is decided usable only when two people agree (maker-checker, as a recalled batch's release
/// is): whoever manages the store's cold chain asks, once the excursion has ended (a reading back in range, or its unit
/// taken out of use), with the evidence the batch is usable (the manufacturer's stability data, for example), and a
/// pharmacist or administrator who may release recalls (<see cref="SupplyChainPermissions.RecallRelease"/>) and did not ask
/// decides, seeing the excursion's span, extreme and duration (and why its unit was taken out of use, if it was), every
/// other hold on the batch, the other excursions it was held for and its time out of range in all. Until
/// then the batch stays held: nothing is sold, dispensed or issued from it; and approved, it goes back into use only if
/// nothing else holds it (<see cref="ColdChainBatchHold.Release"/>), and only if the excursion is as it was when asked (a
/// reading sent late since changes it: stale). Discarding applies at once, as it only makes the control stricter
/// (<see cref="ColdChainService.DiscardAsync"/>).
/// </summary>
public sealed class ColdChainReleaseApprovals(
    HospitalDbContext db, ICurrentUser current, IAuditLogger audit, IApprovals approvals, StockService stock, TimeProvider time)
{
    public const string Kind = "inventory.cold_chain_release";

    /// <summary>Asks a second person to release the held batch as usable, once its excursion has ended.</summary>
    internal async Task<Result<ApprovalRequestDto>> AskAsync(HeldBatch held, string evidence, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(held);
        var (hold, batch, excursion, unitName, holds) = held;
        if (hold.Status != ColdChainHoldStatus.Pending)
        {
            return Error.Rule("cold_chain.hold_decided", $"Batch {hold.BatchNumber} is already decided ({hold.Status}).");
        }

        if (excursion.IsOpen)
        {
            return ColdChainBatchHold.StillOutOfRange;
        }

        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length < ColdChainBatchHold.MinEvidenceLength)
        {
            return Error.Field("evidence", $"Give the evidence the batch is usable (the manufacturer's stability data, for example), at least {ColdChainBatchHold.MinEvidenceLength} characters.");
        }

        var store = await db.Set<Store>().AsNoTracking().Where(s => s.Id == batch.StoreId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        var words = $"{hold.ItemName} batch {hold.BatchNumber}";
        var onHand = StockErrors.Format(batch.QuantityOnHand);
        var others = OtherHolds(hold, batch, holds);
        List<ApprovalDetail> details =
        [
            new("Batch", words),
            new("Store", store),
            new("On hand", onHand),
            new("Excursion", ExcursionWords(excursion, unitName)),
        ];

        // Ended with the unit taken out of use, not with a reading back in range: what was done with the stock is for the
        // approver to weigh.
        if (excursion.OutOfUseReason is { } why)
        {
            details.Add(new("Ended", $"The unit was taken out of use by {excursion.OutOfUseByName ?? "someone"}: {why}"));
        }

        details.Add(new("Now", $"Held: {hold.Reason}"));
        if (others.Count > 0)
        {
            details.Add(new("Also held", string.Join("; ", others)));
        }

        // What else the batch has been through: stability data usually limits the time out of range in all, not each time.
        details.AddRange(await ExposureAsync(hold, excursion, holds, ct));
        details.Add(new("Asked for", "Released for use"));
        details.Add(new("Evidence it is usable", evidence.Trim()));
        details.Add(new("What it changes", others.Count == 0
            ? $"{onHand} of batch {hold.BatchNumber} can be sold, dispensed and issued to patients again."
            : $"Batch {hold.BatchNumber} is decided usable after this excursion; it stays held until each of its other holds is released too."));
        return await approvals.RequestAsync(
            Kind,
            new ApprovalSubject(nameof(ColdChainBatchHold), hold.Id, hold.Version, hold.FacilityId, null),
            new ColdChainReleasePayload(hold.Id, batch.Id, evidence.Trim(), excursion.LowestCelsius, excursion.HighestCelsius, excursion.ReadingsOutOfRange),
            Fit($"{words} in {store}: held after a cold-chain excursion, to released for use", 300),
            details,
            Fit(evidence.Trim(), 500),
            ct);
    }

    /// <summary>The hold ids among these with a release waiting for a second person, and since when.</summary>
    internal Task<IReadOnlyDictionary<Guid, DateTimeOffset>> WaitingAsync(IReadOnlyCollection<Guid> holdIds, CancellationToken ct) =>
        approvals.WaitingSinceAsync(Kind, nameof(ColdChainBatchHold), holdIds, ct);

    /// <summary>
    /// Decides the batch usable, in the approval's transaction, if its hold still waits for the decision it was asked about
    /// and the excursion is as it was then (a reading sent late since, folded into it, makes the request stale: the decision
    /// would be made on less than happened); the batch is released only if no other hold keeps it. Under the batch's (store,
    /// item) lock, which a quarantine, a receipt or a reading sent late that holds it again takes too, so the holds and the
    /// excursion read are the ones in force.
    /// </summary>
    internal async Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<ColdChainReleasePayload>(request.Payload);
        var located = await db.Set<StockBatch>().AsNoTracking().Where(b => b.Id == asked.BatchId).Select(b => new { b.StoreId, b.ItemId }).FirstOrDefaultAsync(ct);
        if (located is null)
        {
            return Error.NotFound(nameof(StockBatch), asked.BatchId);
        }

        await stock.LockAsync([(located.StoreId, located.ItemId)], ct);
        var holds = await db.Set<ColdChainBatchHold>().Where(h => h.BatchId == asked.BatchId).ToListAsync(ct);
        var hold = holds.Find(h => h.Id == asked.HoldId);
        if (hold is null)
        {
            return Error.NotFound(nameof(ColdChainBatchHold), asked.HoldId);
        }

        if (hold.Status != ColdChainHoldStatus.Pending)
        {
            return Error.Rule("approval.stale",
                $"Batch {hold.BatchNumber} was decided ({hold.Status}) after its release was asked for, so nothing was changed.");
        }

        var batch = await db.Set<StockBatch>().FirstAsync(b => b.Id == asked.BatchId, ct);
        var excursion = await db.Set<ColdChainExcursion>().AsNoTracking().FirstAsync(e => e.Id == hold.ExcursionId, ct);
        if (excursion.LowestCelsius != asked.LowestCelsius || excursion.HighestCelsius != asked.HighestCelsius || excursion.ReadingsOutOfRange != asked.ReadingsOutOfRange)
        {
            return Error.Rule("approval.stale",
                $"The excursion changed after the release of batch {hold.BatchNumber} was asked for (readings sent late: it was {excursion.ExtremeWords()}, "
                + $"{excursion.ReadingsOutOfRange} reading{(excursion.ReadingsOutOfRange == 1 ? string.Empty : "s")} out of range), so nothing was changed. Ask again, for the excursion as it is now.");
        }

        var approver = current.DisplayName ?? current.UserName ?? "Unknown";
        var released = hold.Release(batch, excursion, holds, request.RequestedBy, current.UserId, asked.Evidence, approver, time.GetUtcNow());
        if (released.IsFailure)
        {
            return released.Error!;
        }

        var outcome = hold.BatchReleased
            ? $"{hold.ItemName} batch {hold.BatchNumber} released for use"
            : $"{hold.ItemName} batch {hold.BatchNumber} decided usable, but still held ({batch.HoldReasons})";
        audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.cold_chain_released",
            Fit($"{outcome} after the cold-chain excursion, asked for by {request.RequestedByName}, approved by {approver}. Evidence: {asked.Evidence}", 1000))
        {
            EntityType = nameof(StockBatch),
            EntityId = batch.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new { approval = request.Id, requestedBy = request.RequestedBy, excursion = hold.ExcursionId, batchReleased = hold.BatchReleased },
        });
        return Fit(outcome, 500);
    }

    /// <summary>"Fridge 1: 09-Nov-2026 02:00 to 08:15 IST (6 h 15 min), up to 11.2 °C, allowed 2 °C to 8 °C, 4 readings out of range".</summary>
    internal string ExcursionWords(ColdChainExcursion excursion, string unitName) =>
        $"{SpanWords(excursion, unitName)}, allowed {ColdStorageUnit.Celsius(excursion.MinCelsius)} to {ColdStorageUnit.Celsius(excursion.MaxCelsius)}, "
        + $"{excursion.ReadingsOutOfRange} reading{(excursion.ReadingsOutOfRange == 1 ? string.Empty : "s")} out of range";

    /// <summary>"Fridge 1: 09-Nov-2026 02:00 to 08:15 IST (6 h 15 min), up to 11.2 °C".</summary>
    private string SpanWords(ColdChainExcursion excursion, string unitName)
    {
        var from = HospitalClock.ToLocalTime(excursion.StartedAt).ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        var to = excursion.EndedAt is { } ended ? HospitalClock.ToLocalTime(ended).ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture) : "now (still out of range)";
        return $"{unitName}: {from} to {to} IST ({excursion.DurationWords(time.GetUtcNow())}), {excursion.ExtremeWords()}";
    }

    /// <summary>
    /// What the batch has been through besides this excursion: every other excursion it was held for, with its span, extreme
    /// and decision ("Earlier excursions"; "Later excursions" for any that began after this one), and its time out of range
    /// in all, this excursion included and a time two of them share counted once (stability data limits the total).
    /// </summary>
    private async Task<List<ApprovalDetail>> ExposureAsync(
        ColdChainBatchHold hold, ColdChainExcursion excursion, IReadOnlyList<ColdChainBatchHold> holds, CancellationToken ct)
    {
        var others = holds.Where(h => h.Id != hold.Id && h.BatchId == hold.BatchId).ToList();
        var ids = others.Select(h => h.ExcursionId).Distinct().ToList();
        var rows = await (
                from e in db.Set<ColdChainExcursion>().AsNoTracking()
                join u in db.Set<ColdStorageUnit>() on e.UnitId equals u.Id
                where ids.Contains(e.Id)
                select new { Excursion = e, UnitName = u.Name })
            .ToListAsync(ct);
        var lines = (
                from h in others
                join r in rows on h.ExcursionId equals r.Excursion.Id
                orderby r.Excursion.StartedAt
                select (r.Excursion, Words: $"{SpanWords(r.Excursion, r.UnitName)}: {DecisionWords(h)}"))
            .ToList();
        var earlier = lines.Where(l => l.Excursion.StartedAt < excursion.StartedAt).Select(l => l.Words).ToList();
        var later = lines.Where(l => l.Excursion.StartedAt >= excursion.StartedAt).Select(l => l.Words).ToList();
        List<ApprovalDetail> details = [new("Earlier excursions", earlier.Count == 0 ? "None" : Fit(string.Join("; ", earlier), 2000))];
        if (later.Count > 0)
        {
            details.Add(new("Later excursions", Fit(string.Join("; ", later), 2000)));
        }

        var all = lines.Select(l => l.Excursion).Append(excursion).ToList();
        details.Add(new("Time out of range in all",
            $"{ColdChainExcursion.Words(ColdChainExcursion.TimeOutOfRange(all, time.GetUtcNow()))} over {all.Count} excursion{(all.Count == 1 ? string.Empty : "s")}"));
        return details;
    }

    private static string DecisionWords(ColdChainBatchHold hold) => hold.Status switch
    {
        ColdChainHoldStatus.Released => hold.DecidedByName is { } by ? $"decided usable by {by}" : "decided usable",
        ColdChainHoldStatus.Discarded => hold.SpentAt is null ? "decided discard" : "decided discard, written off",
        _ => "waiting for its decision",
    };

    /// <summary>What else holds the batch: its own hold (a quality hold or a recall) and the other excursions' holds that keep it.</summary>
    private static List<string> OtherHolds(ColdChainBatchHold hold, StockBatch batch, IEnumerable<ColdChainBatchHold> holds)
    {
        var others = new List<string>();
        if (batch.BlockReason is { } own)
        {
            others.Add($"{(batch.IsRecalled ? "on recall" : "on hold")}: {own}");
        }

        foreach (var other in holds.Where(h => h.Id != hold.Id && h.BatchId == batch.Id))
        {
            if (other.Status == ColdChainHoldStatus.Pending)
            {
                others.Add($"{other.Reason} (waiting for its own decision)");
            }
            else if (other.Status == ColdChainHoldStatus.Discarded && other.SpentAt is null && batch.QuantityOnHand > 0)
            {
                others.Add($"{other.Reason} (decided discard)");
            }
        }

        return others;
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>A batch held by a cold-chain excursion released for use: the store asks, a pharmacist or administrator who did not ask decides.</summary>
internal sealed class ColdChainReleaseApproval(ColdChainReleaseApprovals releases) : IApprovalAction
{
    public string Kind => ColdChainReleaseApprovals.Kind;

    public string Title => "Cold-chain batch released";

    public string ApprovePermission => SupplyChainPermissions.RecallRelease;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => releases.ApplyAsync(request, ct);
}
