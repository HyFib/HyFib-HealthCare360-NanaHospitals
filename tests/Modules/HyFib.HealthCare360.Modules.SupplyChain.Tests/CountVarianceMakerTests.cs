namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// Maker-checker on a physical count's variances (SC-4, T3): whoever entered counts on the sheet made the variances as much
/// as whoever submitted it, so none of them approves the write-off. Before, only the submitter was refused: an
/// administrator could type the counts, have a store keeper submit them, and approve the variance.
/// </summary>
public sealed class CountVarianceMakerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly Guid StoreKeeper = Guid.CreateVersion7();
    private static readonly Guid Approver = Guid.CreateVersion7();

    private static (PhysicalStockCount Count, StockCountLine Line) Sheet()
    {
        var count = new PhysicalStockCount { Number = "NHPSC2600009" };
        var line = new StockCountLine { BatchId = Guid.CreateVersion7(), ItemName = "Gauze swab 10 x 10 cm", BatchNumber = "GZ2611", SystemQuantity = 200 };
        count.Lines.Add(line);
        return (count, line);
    }

    private static StockAdjustment Variance(Guid requestedBy) => new()
    {
        Number = "NHADJ2600031",
        Reason = AdjustmentReason.CountVariance,
        RequestedByUserId = requestedBy,
        Lines = [new StockAdjustmentLine { ItemName = "Gauze swab 10 x 10 cm", BatchNumber = "GZ2611", QuantityChange = -15 }],
    };

    [Fact]
    public void Whoever_entered_counts_cannot_approve_the_variance_another_submitted()
    {
        var (count, line) = Sheet();
        count.RecordCount(line.Id, 185, "Two packets torn", Administrator).IsSuccess.ShouldBeTrue();
        var variance = Variance(requestedBy: StoreKeeper);

        var refused = variance.Approve(Administrator, Now, count.CountedByUserIds);

        refused.Error!.Code.ShouldBe("adjustment.self_approval");
        refused.Error.Message.ShouldContain("You entered counts");
        variance.Status.ShouldBe(AdjustmentStatus.PendingApproval);
        variance.Approve(Approver, Now, count.CountedByUserIds).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Whoever_submitted_the_count_still_cannot_approve_it()
    {
        var (count, line) = Sheet();
        count.RecordCount(line.Id, 185, null, Administrator).IsSuccess.ShouldBeTrue();

        Variance(requestedBy: StoreKeeper).Approve(StoreKeeper, Now, count.CountedByUserIds).Error!.Code.ShouldBe("adjustment.self_approval");
    }

    [Fact]
    public void Every_counter_is_kept_once_through_a_recount()
    {
        var (count, line) = Sheet();
        count.RecordCount(line.Id, 185, null, StoreKeeper).IsSuccess.ShouldBeTrue();
        count.RecordCount(line.Id, 186, null, Administrator).IsSuccess.ShouldBeTrue();
        count.RecordCount(line.Id, 186, null, StoreKeeper).IsSuccess.ShouldBeTrue();
        count.Submit(new Dictionary<Guid, decimal> { [line.BatchId] = 200 }, Now).IsSuccess.ShouldBeTrue();

        // The variance is rejected and counted again by someone else: the first counters stay makers of the sheet.
        count.ReopenForRecount();
        count.RecordCount(line.Id, 190, "Recounted the rack", Approver).IsSuccess.ShouldBeTrue();

        count.CountedByUserIds.ShouldBe([StoreKeeper, Administrator, Approver]);
    }

    [Fact]
    public void A_refused_count_does_not_make_a_counter()
    {
        var (count, line) = Sheet();

        count.RecordCount(line.Id, -1, null, Administrator).Error!.Code.ShouldBe("count.negative");

        count.CountedByUserIds.ShouldBeEmpty();
    }

    [Fact]
    public void An_adjustment_raised_by_hand_needs_only_someone_other_than_its_requester() =>
        Variance(requestedBy: StoreKeeper).Approve(Administrator, Now).IsSuccess.ShouldBeTrue();
}
