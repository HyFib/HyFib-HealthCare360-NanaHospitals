using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// An excursion quarantines the cold-chain stock of the unit's store: every batch with stock is held, whatever already holds
/// it, and the excursion records each. A batch carries one hold per excursion beside its own (a quality hold, a recall),
/// neither erasing the other, and goes back into use only when no hold of any kind is left: a release (evidence and a second
/// person, once the excursion has ended) or a discard decides one excursion's hold, not the others.
/// </summary>
public sealed class ColdChainQuarantineTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 8, 20, 30, 0, TimeSpan.Zero); // 02:00 IST on the 9th
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private const string Evidence = "Manufacturer stability data: 14 days at 25 C";

    private static StockBatch Batch(string number, decimal quantity = 10)
    {
        var batch = new StockBatch { Id = Guid.NewGuid(), BatchNumber = number, ItemId = Guid.NewGuid(), StoreId = Guid.NewGuid() };
        if (quantity > 0)
        {
            batch.Receive(quantity, 5m).IsSuccess.ShouldBeTrue();
        }

        return batch;
    }

    private static ColdStorageUnit Fridge() => new() { Code = "F1", Name = "Pharmacy fridge", MinCelsius = 2, MaxCelsius = 8 };

    /// <summary>An excursion still open: the unit read 11 °C at <paramref name="from"/>.</summary>
    private static (ColdStorageUnit Unit, ColdChainExcursion Excursion) Open(DateTimeOffset? from = null)
    {
        var unit = Fridge();
        var at = from ?? Start;
        return (unit, unit.Record(TemperatureReading.For(unit, at, 11m, TemperatureSource.Logger, at), null).ShouldNotBeNull());
    }

    /// <summary>An excursion from <paramref name="from"/> that ended an hour later, back at 5 °C.</summary>
    private static ColdChainExcursion Ended(DateTimeOffset? from = null)
    {
        var (unit, excursion) = Open(from);
        var back = excursion.StartedAt.AddHours(1);
        unit.Record(TemperatureReading.For(unit, back, 5m, TemperatureSource.Logger, back), excursion);
        excursion.IsOpen.ShouldBeFalse();
        return excursion;
    }

    private static ColdChainBatchHold HoldOf(ColdChainExcursion excursion, StockBatch batch) =>
        excursion.Quarantine("Pharmacy fridge", [new(batch, "Insulin", true)]).ShouldHaveSingleItem();

    [Fact]
    public void An_excursion_holds_every_cold_chain_batch_with_stock_even_one_already_on_a_hold_of_its_own()
    {
        var insulin = Batch("G12");
        var vaccine = Batch("V7");
        var empty = Batch("G10", quantity: 0);
        var recalled = Batch("G11");
        recalled.Block("Recall RC-1", recall: true);
        var paracetamol = Batch("P1");
        var (_, excursion) = Open();

        var holds = excursion.Quarantine("Pharmacy fridge", [
            new(insulin, "Insulin glargine", true), new(vaccine, "Hep B vaccine", true), new(empty, "Insulin glargine", true),
            new(recalled, "Insulin glargine", true), new(paracetamol, "Paracetamol", false)]);

        holds.Select(h => h.BatchNumber).ShouldBe(["G12", "V7", "G11"]);
        (insulin.IsBlocked, vaccine.IsBlocked, empty.IsBlocked, paracetamol.IsBlocked).ShouldBe((true, true, false, false));
        (recalled.BlockReason, recalled.IsRecalled).ShouldBe(("Recall RC-1", true), "the recall is not overwritten");
        recalled.ColdChainHoldReason.ShouldNotBeNull().ShouldContain("Pharmacy fridge");
        insulin.BlockReason.ShouldBeNull("the cold-chain hold is not a hold of the batch's own");
        insulin.ColdChainHoldReason.ShouldNotBeNull().ShouldContain("09-Nov-2026 02:00", Case.Sensitive, "the start of the excursion in India time");
        insulin.EnsureIssuable(new DateOnly(2026, 11, 9)).Error!.Message.ShouldContain("Cold-chain excursion at Pharmacy fridge");
        recalled.HoldReasons.ShouldBe($"Recall RC-1; {recalled.ColdChainHoldReason}");
    }

    [Fact]
    public void A_batch_on_a_quality_hold_when_the_excursion_starts_stays_blocked_when_its_quality_hold_is_released()
    {
        var batch = Batch("G12");
        batch.Block("Quality hold: label check");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);

        batch.Unblock();

        (batch.IsBlocked, batch.BlockReason).ShouldBe((true, (string?)null), "the excursion's hold still waits for its decision");
        batch.EnsureIssuable(new DateOnly(2026, 11, 9)).IsFailure.ShouldBeTrue();
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();
        (batch.IsBlocked, hold.BatchReleased).ShouldBe((false, true));
    }

    [Fact]
    public void A_quality_hold_placed_over_a_cold_chain_hold_neither_erases_it_nor_releases_it()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);
        var held = batch.ColdChainHoldReason;

        batch.Block("Quality hold: x").IsSuccess.ShouldBeTrue();
        batch.Unblock();

        (batch.IsBlocked, batch.ColdChainHoldReason).ShouldBe((true, held), "releasing the quality hold leaves the excursion's");
        hold.Status.ShouldBe(ColdChainHoldStatus.Pending);
    }

    [Fact]
    public void A_second_excursion_holds_a_batch_again_and_it_is_released_only_when_both_are_decided()
    {
        var batch = Batch("G12");
        var first = Ended(Start);
        var second = Ended(Start.AddHours(3));
        var firstHold = HoldOf(first, batch);
        var secondHold = HoldOf(second, batch);
        List<ColdChainBatchHold> holds = [firstHold, secondHold];

        firstHold.Release(batch, first, holds, Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, firstHold.BatchReleased).ShouldBe((true, false), "the second excursion's hold still waits");
        batch.ColdChainHoldReason.ShouldBe(secondHold.Reason);
        secondHold.Release(batch, second, holds, Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();
        (batch.IsBlocked, batch.ColdChainHoldReason, secondHold.BatchReleased).ShouldBe((false, (string?)null, true));
    }

    [Fact]
    public void A_batch_decided_usable_after_one_excursion_and_discarded_after_another_stays_blocked()
    {
        var batch = Batch("G12");
        var first = Ended(Start);
        var second = Ended(Start.AddHours(3));
        var firstHold = HoldOf(first, batch);
        var secondHold = HoldOf(second, batch);
        List<ColdChainBatchHold> holds = [firstHold, secondHold];

        secondHold.Discard(batch, holds, Guid.NewGuid(), Maker, "Maker", Start).IsSuccess.ShouldBeTrue();
        firstHold.Release(batch, first, holds, Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, firstHold.BatchReleased).ShouldBe((true, false));
        batch.ColdChainHoldReason.ShouldBe(secondHold.Reason);
    }

    [Fact]
    public void Release_needs_the_excursion_ended_a_different_person_than_the_one_who_asked_and_evidence_of_ten_characters()
    {
        var batch = Batch("G12");
        var (unit, excursion) = Open();
        var hold = HoldOf(excursion, batch);

        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).Error!.Code.ShouldBe("cold_chain.excursion_open");
        unit.Record(TemperatureReading.For(unit, Start.AddHours(2), 5m, TemperatureSource.Manual, Start.AddHours(2)), excursion);

        hold.Release(batch, excursion, [hold], Maker, Maker, Evidence, "Maker", Start).Error!.Code.ShouldBe("cold_chain.self_release");
        hold.Release(batch, excursion, [hold], Maker, Checker, "  too short  ", "Checker", Start).IsFailure.ShouldBeTrue();
        (batch.IsBlocked, hold.Status).ShouldBe((true, ColdChainHoldStatus.Pending));

        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();
        (batch.IsBlocked, hold.Status, hold.BatchReleased).ShouldBe((false, ColdChainHoldStatus.Released, true));
        hold.Evidence.ShouldBe(Evidence);
    }

    [Fact]
    public void A_hold_releases_only_its_own_batch_and_only_once()
    {
        var batch = Batch("G12");
        var other = Batch("G13");
        other.Block("Quality hold: cracked pen");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);

        hold.Release(other, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).Error!.Code.ShouldBe("cold_chain.wrong_batch");
        other.IsBlocked.ShouldBeTrue();

        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).Error!.Code.ShouldBe("cold_chain.hold_decided");
    }

    [Fact]
    public void A_batch_recalled_after_the_excursion_stays_blocked_on_its_recall_when_the_hold_is_released()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);
        batch.Block("Manufacturer recall RC-9", recall: true);

        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, batch.IsRecalled, hold.BatchReleased).ShouldBe((true, true, false));
        (batch.BlockReason, batch.ColdChainHoldReason).ShouldBe(("Manufacturer recall RC-9", (string?)null));
    }

    [Fact]
    public void Discarding_keeps_the_batch_blocked_while_it_has_stock_and_closes_the_decision()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);
        var adjustment = Guid.NewGuid();

        hold.Discard(batch, [hold], adjustment, Maker, "Maker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, hold.Status, hold.AdjustmentId).ShouldBe((true, ColdChainHoldStatus.Discarded, (Guid?)adjustment));
        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeTrue();
        batch.Unblock();
        batch.IsBlocked.ShouldBeTrue("a discarded batch is not released by releasing a hold of its own");
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).Error!.Code.ShouldBe("cold_chain.hold_decided");
        hold.Discard(batch, [hold], null, Maker, "Maker", Start).Error!.Code.ShouldBe("cold_chain.hold_decided");
    }

    [Fact]
    public void Discarding_holds_again_a_batch_whose_cold_chain_hold_had_been_lifted()
    {
        var batch = Batch("G12");
        var hold = HoldOf(Ended(), batch);
        batch.LiftColdChainHold();

        hold.Discard(batch, [hold], null, Maker, "Maker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, batch.ColdChainHoldReason).ShouldBe((true, hold.Reason));
    }

    [Fact]
    public void Once_a_discarded_batch_is_empty_its_holds_no_longer_keep_it_blocked()
    {
        var batch = Batch("G12");
        var hold = HoldOf(Ended(), batch);
        hold.Discard(batch, [hold], null, Maker, "Maker", Start);

        batch.Adjust(-10m).IsSuccess.ShouldBeTrue(); // the write-off approved

        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeFalse();
        var pending = HoldOf(Ended(Start.AddHours(5)), Batch("G14"));
        ColdChainBatchHold.KeepsBlocked(Batch("G14", quantity: 0), [pending]).ShouldBeFalse("only the batch's own holds count");
    }

    [Fact]
    public void A_discard_spent_when_its_batch_was_emptied_keeps_nothing_blocked_once_the_lot_comes_in_again()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);
        hold.Discard(batch, [hold], Guid.NewGuid(), Maker, "Maker", Start);
        batch.Adjust(-10m).IsSuccess.ShouldBeTrue(); // the write-off approved: the batch is empty

        hold.Spend(Start.AddHours(1)).ShouldBeTrue();
        hold.Spend(Start.AddHours(2)).ShouldBeFalse("spent once");
        hold.SpentAt.ShouldBe(Start.AddHours(1));
        batch.Receive(10m, 5m).IsSuccess.ShouldBeTrue(); // the same lot, fresh, into the same batch
        batch.LiftColdChainHold();

        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeFalse("the discarded stock is gone; the stock now on the batch was never exposed");
        batch.Block("Quality hold: label check").IsSuccess.ShouldBeTrue();
        batch.Unblock();
        batch.IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public void A_discard_not_spent_keeps_the_stock_on_its_batch_blocked_and_only_a_discard_is_spent()
    {
        var batch = Batch("G12");
        var hold = HoldOf(Ended(), batch);
        hold.Spend(Start).ShouldBeFalse("a hold waiting for its decision is not a discard");

        hold.Discard(batch, [hold], Guid.NewGuid(), Maker, "Maker", Start);

        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeTrue("its write-off has not emptied the batch");
        hold.SpentAt.ShouldBeNull();
    }

    [Fact]
    public void A_discard_decided_on_a_batch_already_written_off_is_spent_at_once_and_holds_nothing_received_later()
    {
        var batch = Batch("G12");
        var hold = HoldOf(Ended(), batch);
        batch.Adjust(-10m).IsSuccess.ShouldBeTrue(); // written off by an ordinary adjustment before the decision
        var decided = Start.AddHours(2);

        hold.Discard(batch, [hold], null, Maker, "Maker", decided).IsSuccess.ShouldBeTrue();

        hold.SpentAt.ShouldBe(decided, "nothing was left on the batch to discard");
        (batch.IsBlocked, batch.ColdChainHoldReason).ShouldBe((false, (string?)null));
        batch.Receive(10m, 5m).IsSuccess.ShouldBeTrue(); // the same lot, fresh, after the excursion
        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeFalse("the stock now on the batch was never exposed");
        batch.Block("Quality hold: label check").IsSuccess.ShouldBeTrue();
        batch.Unblock();
        batch.IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public void A_discard_decided_on_an_empty_batch_another_excursion_still_holds_leaves_it_held_by_that_one()
    {
        var batch = Batch("G12");
        var first = HoldOf(Ended(Start), batch);
        var second = HoldOf(Ended(Start.AddHours(3)), batch);
        batch.Adjust(-10m).IsSuccess.ShouldBeTrue();

        first.Discard(batch, [first, second], null, Maker, "Maker", Start.AddHours(5)).IsSuccess.ShouldBeTrue();

        first.SpentAt.ShouldNotBeNull();
        (batch.IsBlocked, batch.ColdChainHoldReason).ShouldBe((true, second.Reason), "the second excursion's hold still waits for its decision");
    }

    [Fact]
    public void An_excursion_ended_when_its_unit_was_taken_out_of_use_has_its_batches_decided_as_any_ended_one()
    {
        var batch = Batch("G12");
        var (unit, excursion) = Open();
        var hold = HoldOf(excursion, batch);
        var at = Start.AddHours(5);

        var refused = unit.TakeOutOfUse(excursion, "  too short ", Maker, "Ravi", at);

        refused.Error!.Fields!.ShouldContainKey("outOfUseReason");
        (unit.IsActive, unit.OpenExcursionId, excursion.IsOpen).ShouldBe((true, (Guid?)excursion.Id, true), "nothing changes without the reason");
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", at).Error!.Code.ShouldBe("cold_chain.excursion_open");

        unit.TakeOutOfUse(excursion, "  Compressor failed; insulin moved to the IP pharmacy fridge  ", Maker, "Ravi", at).IsSuccess.ShouldBeTrue();

        (unit.IsActive, unit.OpenExcursionId, unit.OutOfUseFrom).ShouldBe((false, (Guid?)null, (DateTimeOffset?)at));
        (excursion.IsOpen, excursion.EndedAt, excursion.OutOfUseByUserId, excursion.OutOfUseByName).ShouldBe((false, (DateTimeOffset?)at, (Guid?)Maker, "Ravi"));
        excursion.OutOfUseReason.ShouldBe("Compressor failed; insulin moved to the IP pharmacy fridge");
        excursion.DurationWords(at.AddHours(10)).ShouldBe("5 h", "the stock's exposure ended when the unit was taken out of use");
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", at).IsSuccess.ShouldBeTrue();
        (batch.IsBlocked, hold.BatchReleased).ShouldBe((false, true));
    }

    [Fact]
    public void A_later_excursions_hold_decided_usable_releases_a_batch_whose_earlier_discard_is_spent()
    {
        var batch = Batch("G12");
        var first = Ended(Start);
        var discarded = HoldOf(first, batch);
        discarded.Discard(batch, [discarded], Guid.NewGuid(), Maker, "Maker", Start);
        batch.Adjust(-10m);
        discarded.Spend(Start.AddHours(1));
        batch.LiftColdChainHold();
        batch.Receive(10m, 5m);
        var second = Ended(Start.AddHours(5));
        var held = HoldOf(second, batch);

        held.Release(batch, second, [discarded, held], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();

        (batch.IsBlocked, held.BatchReleased).ShouldBe((false, true), "the spent discard does not hold the fresh stock");
    }

    [Fact]
    public void A_hold_decided_usable_is_reopened_with_the_batch_blocked_again_under_its_reason_and_the_decision_cleared()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue();
        batch.Deduct(4m).IsSuccess.ShouldBeTrue(); // issued again meanwhile

        hold.Reopen(batch);

        (hold.Status, hold.Evidence, hold.DecidedByName, hold.DecidedAt, hold.BatchReleased).ShouldBe(
            (ColdChainHoldStatus.Pending, (string?)null, (string?)null, (DateTimeOffset?)null, false));
        hold.QuantityAtHold.ShouldBe(6m, "what is on the batch when it is held again");
        (batch.IsBlocked, batch.ColdChainHoldReason).ShouldBe((true, hold.Reason));
        batch.EnsureIssuable(new DateOnly(2026, 11, 9)).IsFailure.ShouldBeTrue();
        hold.Release(batch, excursion, [hold], Maker, Checker, Evidence, "Checker", Start).IsSuccess.ShouldBeTrue("decided anew, with a second person");
        Should.Throw<ArgumentException>(() => hold.Reopen(Batch("G13")));
    }

    [Fact]
    public void A_spent_discard_reopened_waits_for_a_new_decision_with_no_write_off_or_spending_left_on_it()
    {
        var batch = Batch("G12");
        var hold = HoldOf(Ended(), batch);
        hold.Discard(batch, [hold], Guid.NewGuid(), Maker, "Maker", Start);
        batch.Adjust(-10m);
        hold.Spend(Start);
        batch.LiftColdChainHold();
        batch.Receive(10m, 5m);

        hold.Reopen(batch);

        (hold.Status, hold.AdjustmentId, hold.SpentAt).ShouldBe((ColdChainHoldStatus.Pending, (Guid?)null, (DateTimeOffset?)null));
        ColdChainBatchHold.KeepsBlocked(batch, [hold]).ShouldBeTrue();
        batch.IsBlocked.ShouldBeTrue();
    }

    [Theory]
    [InlineData(11, 9, 12, true)] // warmer than its highest
    [InlineData(11, 9, 10, false)] // within what was recorded
    [InlineData(11, 9, 8.5, false)] // warm, below its lowest, yet milder
    [InlineData(11, 9, 1, true)] // freezing, in a fridge that ran warm
    [InlineData(1, 0, -1, true)] // colder than its lowest
    [InlineData(1, 0, 1.5, false)] // cold, above its highest, yet milder
    [InlineData(1, 0, 9, true)] // warm, in a fridge that ran cold
    public void A_reading_shows_an_excursion_worse_only_beyond_its_extreme_on_the_side_it_is_out_of_range(
        double first, double second, double late, bool worse)
    {
        var unit = Fridge();
        var excursion = unit.Record(TemperatureReading.For(unit, Start, ExactDecimal.From(first), TemperatureSource.Logger, Start), null).ShouldNotBeNull();
        unit.Record(TemperatureReading.For(unit, Start.AddMinutes(10), ExactDecimal.From(second), TemperatureSource.Logger, Start), excursion);

        excursion.IsWorsenedBy(TemperatureReading.For(unit, Start.AddMinutes(5), ExactDecimal.From(late), TemperatureSource.Logger, Start)).ShouldBe(worse);
    }

    [Fact]
    public void An_extreme_is_said_for_the_readings_given_against_the_excursions_range()
    {
        var (_, excursion) = Open(); // 11 °C so far

        excursion.ExtremeWords().ShouldBe("up to 11 °C");
        excursion.ExtremeWords(11m, 27m).ShouldBe("up to 27 °C", "as the readings still to be folded in make it");
        excursion.ExtremeWords(-1m, 11m).ShouldBe("between -1 °C and 11 °C");
        excursion.ExtremeWords(-1m, 5m).ShouldBe("down to -1 °C");
    }

    [Fact]
    public void A_batchs_time_out_of_range_counts_each_span_once_and_an_excursion_still_open_until_now()
    {
        var unit = Fridge();
        var twoHours = ColdChainExcursion.Missed(unit, TemperatureReading.For(unit, Start, 11m, TemperatureSource.Logger, Start), Start.AddHours(2));
        var overlapping = ColdChainExcursion.Missed(unit, TemperatureReading.For(unit, Start.AddHours(1), 11m, TemperatureSource.Logger, Start), Start.AddHours(3));
        var adjacent = ColdChainExcursion.Missed(unit, TemperatureReading.For(unit, Start.AddHours(3), 11m, TemperatureSource.Logger, Start), Start.AddHours(4));
        var (_, open) = Open(Start.AddHours(10));

        ColdChainExcursion.TimeOutOfRange([twoHours], Start).ShouldBe(TimeSpan.FromHours(2));
        ColdChainExcursion.TimeOutOfRange([adjacent, overlapping, twoHours, twoHours], Start).ShouldBe(TimeSpan.FromHours(4), "three spans running into each other, one listed twice");
        ColdChainExcursion.TimeOutOfRange([twoHours, open], Start.AddHours(10.5)).ShouldBe(TimeSpan.FromHours(2.5));
        ColdChainExcursion.TimeOutOfRange([], Start).ShouldBe(TimeSpan.Zero);
        ColdChainExcursion.Words(TimeSpan.FromMinutes(375)).ShouldBe("6 h 15 min");
    }

    [Fact]
    public void A_late_reading_out_of_range_before_the_open_excursion_is_an_excursion_missed()
    {
        var unit = Fridge();
        var morning = Start.AddHours(6); // 08:00 IST
        unit.Record(TemperatureReading.For(unit, morning, 5m, TemperatureSource.Manual, morning), null).ShouldBeNull();

        var night = TemperatureReading.For(unit, Start.AddHours(-1), 11m, TemperatureSource.Logger, morning.AddHours(1));
        unit.Record(night, null).ShouldBeNull("the unit's state moves on nothing older than its last reading");
        unit.IsMissedExcursion(night, null).ShouldBeTrue();
        unit.IsMissedExcursion(TemperatureReading.For(unit, Start.AddHours(-1), 5m, TemperatureSource.Logger, morning), null).ShouldBeFalse("in range");
        (unit.OpenExcursionId, unit.LastCelsius).ShouldBe(((Guid?)null, 5m));

        var open = unit.Record(TemperatureReading.For(unit, morning.AddHours(1), 12m, TemperatureSource.Manual, morning.AddHours(1)), null).ShouldNotBeNull();
        unit.Record(TemperatureReading.For(unit, morning.AddHours(2), 12.5m, TemperatureSource.Manual, morning.AddHours(2)), open).ShouldBeNull();
        var during = TemperatureReading.For(unit, morning.AddMinutes(90), 13m, TemperatureSource.Logger, morning.AddHours(3));
        unit.Record(during, open).ShouldBeNull();
        unit.IsMissedExcursion(during, open).ShouldBeFalse("sent late, but during the open excursion: it widens that one");
        open.HighestCelsius.ShouldBe(13m);
        unit.IsMissedExcursion(night, open).ShouldBeTrue("before the open excursion began");
    }

    [Fact]
    public void An_excursion_missed_spans_from_the_late_reading_to_the_first_back_in_range_and_says_so_on_the_batches()
    {
        var unit = Fridge();
        var night = TemperatureReading.For(unit, Start.AddHours(-1), 11m, TemperatureSource.Logger, Start.AddHours(7)); // 01:00 IST
        var missed = ColdChainExcursion.Missed(unit, night, Start.AddHours(1)); // back in range at 03:00 IST

        (missed.IsOpen, missed.StartedAt, missed.EndedAt, missed.HighestCelsius).ShouldBe((false, night.TakenAt, (DateTimeOffset?)Start.AddHours(1), 11m));
        (missed.Covers(Start), missed.Covers(Start.AddHours(2))).ShouldBe((true, false));
        missed.DurationWords(Start.AddDays(1)).ShouldBe("2 h");
        var batch = Batch("G12");
        missed.Quarantine("Pharmacy fridge", [new(batch, "Insulin", true)], foundLate: true).ShouldHaveSingleItem();
        batch.ColdChainHoldReason.ShouldBe("Cold-chain excursion at Pharmacy fridge from 09-Nov-2026 01:00 to 09-Nov-2026 03:00 IST, found in readings sent late");
    }

    [Fact]
    public void An_excursion_does_not_hold_the_same_batch_twice()
    {
        var batch = Batch("G12");
        var excursion = Ended();
        var hold = HoldOf(excursion, batch);

        excursion.Quarantine("Pharmacy fridge", [new(batch, "Insulin", true), new(batch, "Insulin", true)], new HashSet<Guid> { hold.BatchId }).ShouldBeEmpty();
        excursion.Quarantine("Pharmacy fridge", [new(Batch("G13"), "Insulin", true), new(batch, "Insulin", true)], new HashSet<Guid> { hold.BatchId })
            .ShouldHaveSingleItem().BatchNumber.ShouldBe("G13");
    }

    [Fact]
    public void How_long_an_excursion_lasted_is_said_in_hours_and_minutes()
    {
        var (_, excursion) = Open();
        excursion.DurationWords(Start.AddMinutes(40)).ShouldBe("40 min");
        excursion.DurationWords(Start.AddMinutes(375)).ShouldBe("6 h 15 min");
    }

    [Theory]
    [InlineData("Stability data: 28 days below 30 C", null)]
    [InlineData("too short", "at least 10 characters")]
    [InlineData("   short    ", "at least 10 characters")]
    [InlineData("Stability data:\u0007 28 days below 30 C", "Contains characters that are not allowed.")]
    public void The_evidence_is_ten_characters_besides_spaces_and_a_control_character_is_refused_as_such(string evidence, string? message)
    {
        var errors = new ColdChainUsableRequestValidator().Validate(new ColdChainUsableRequest(evidence)).Errors;

        if (message is null)
        {
            errors.ShouldBeEmpty();
        }
        else
        {
            errors.ShouldHaveSingleItem().ErrorMessage.ShouldContain(message);
        }
    }
}
