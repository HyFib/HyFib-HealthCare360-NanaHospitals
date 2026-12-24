using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// The counter refuses a batch that expires within 90 days (PH-01, PH-02). The pharmacist can sell one with a reason only
/// while the store has nothing longer-dated, and only when the batch lasts the course. A sale entered from paper is judged
/// on the day written on it, and is not refused for what the store holds now.
/// </summary>
public sealed class ShortDatedSalesTests
{
    private const string Reason = "Nothing longer-dated until the next delivery";
    private static readonly DateOnly Today = new(2026, 12, 24);

    [Theory]
    [InlineData(0, true)]
    [InlineData(89, true)]
    [InlineData(90, true)]
    [InlineData(91, false)]
    public void A_batch_is_short_dated_up_to_and_on_the_90th_day(int daysLeft, bool shortDated) =>
        ShortDatedSales.IsShortDated(Today.AddDays(daysLeft), Today).ShouldBe(shortDated);

    [Fact]
    public void A_batch_without_an_expiry_date_is_not_short_dated() => ShortDatedSales.IsShortDated(null, Today).ShouldBeFalse();

    [Fact]
    public void Longer_dated_stock_needs_no_reason_and_leaves_the_short_dated_out()
    {
        var line = Line(5m);
        Check([line], Batch("S", 40), Batch("L", 200)).Value[line.Key].ShouldBe(91);
    }

    [Fact]
    public void A_short_dated_batch_is_refused_while_longer_dated_stock_is_left_even_with_a_reason()
    {
        var short40 = Batch("S", 40);
        var refused = Check([Line(1m, short40, course: 5, reason: Reason)], short40, Batch("L", 200, 1m)).Error.ShouldNotBeNull();
        refused.Code.ShouldBe("pharmacy.short_dated");
        refused.Message.ShouldContain("batch S");
        refused.Message.ShouldContain("Sell batch L instead");
    }

    [Fact]
    public void More_than_the_longer_dated_stock_is_refused_saying_how_much_there_is() =>
        Check([Line(6m, course: 5, reason: Reason)], Batch("S", 40), Batch("L", 200, 4m)).Error.ShouldNotBeNull().Message.ShouldContain("only 4 in stock");

    [Fact]
    public void With_nothing_longer_dated_it_is_refused_until_there_is_a_reason_and_a_course()
    {
        var batch = Batch("S", 40);
        Check([Line(1m, course: 5)], batch).Error.ShouldNotBeNull().Message.ShouldContain("Give the reason");
        Check([Line(1m, course: 5, reason: "   ")], batch).Error.ShouldNotBeNull().Message.ShouldContain("Give the reason");
        Check([Line(1m, reason: Reason)], batch).Error.ShouldNotBeNull().Message.ShouldContain("how many days");
        var line = Line(1m, course: 5, reason: Reason);
        Check([line], batch).Value[line.Key].ShouldBe(5);
    }

    [Fact]
    public void A_batch_sold_with_a_reason_must_last_the_whole_course()
    {
        var batch = Batch("S", 40);
        Check([Line(1m, batch, course: 40, reason: Reason)], batch).IsSuccess.ShouldBeTrue();
        Check([Line(1m, batch, course: 41, reason: Reason)], batch).Error.ShouldNotBeNull().Message.ShouldContain("before the 41-day course ends");
        Check([Line(1m, course: 41, reason: Reason)], batch).Error.ShouldNotBeNull().Message.ShouldContain("nothing in stock lasts the 41-day course");
        Check([Line(12m, course: 40, reason: Reason)], batch, Batch("T", 20)).Error.ShouldNotBeNull().Message.ShouldContain("only 10 in stock lasts");
    }

    [Fact]
    public void An_item_with_no_stock_or_a_batch_that_can_not_be_sold_is_left_to_the_stock_to_refuse()
    {
        Check([Line(1m)]).IsSuccess.ShouldBeTrue();
        Check([Line(1m, Batch("Held", 40))], Batch("L", 200)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_sale_from_paper_is_judged_on_its_own_day()
    {
        // 88 days are left today; on the paper's day, three days ago, 91 were.
        var batch = Batch("S", 88);
        var line = Line(1m, batch);
        FromPaper([line], Today.AddDays(-3), batch).Value[line.Key].ShouldBe(0);
        FromPaper([line], Today.AddDays(-2), batch).Error.ShouldNotBeNull().Message.ShouldContain("Give the reason it was sold short-dated");
    }

    [Fact]
    public void A_sale_from_paper_needs_only_the_reason_whatever_is_in_stock_now()
    {
        var batch = Batch("S", 40);
        var line = Line(1m, batch, reason: Reason);
        FromPaper([line], Today, batch, Batch("L", 200)).Value[line.Key].ShouldBe(0);

        // With no batch named, it takes the longer-dated stock when that covers it, and needs the reason when it does not.
        var unnamed = Line(5m);
        FromPaper([unnamed], Today, batch, Batch("L", 200)).Value[unnamed.Key].ShouldBe(91);
        FromPaper([unnamed], Today, batch, Batch("L", 200, 4m)).IsFailure.ShouldBeTrue();
    }

    private static Result<IReadOnlyDictionary<Guid, int>> Check(CounterStockLine[] lines, params SellableBatch[] batches) =>
        ShortDatedSales.Check("Paracetamol", lines, batches, Today);

    private static Result<IReadOnlyDictionary<Guid, int>> FromPaper(CounterStockLine[] lines, DateOnly saleDay, params SellableBatch[] batches) =>
        ShortDatedSales.CheckFromPaper("Paracetamol", lines, batches, saleDay, Today);

    private static SellableBatch Batch(string number, int daysLeft, decimal available = 10m) =>
        new(Guid.CreateVersion7(), number, Today.AddDays(daysLeft), available);

    private static CounterStockLine Line(decimal quantity, SellableBatch? batch = null, int? course = null, string? reason = null) =>
        new(Guid.CreateVersion7(), quantity, batch?.BatchId, course, reason);
}
