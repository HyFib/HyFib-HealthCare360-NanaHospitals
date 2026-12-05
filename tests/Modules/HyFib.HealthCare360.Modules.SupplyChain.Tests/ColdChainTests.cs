using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// The cold-chain log's rules: a reading out of range opens one excursion and later ones extend it until one is back in
/// range; a logger's late readings do not reopen anything; a unit taken out of use only with a reason, what it reads while
/// out of use kept marked and holding nothing, what was read before it a reading sent late, and back in use clean; the
/// twice-daily checks, their windows and when one is excused; logger keys.
/// </summary>
public sealed class ColdChainTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 8, 6, 30, 0, TimeSpan.Zero); // 12:00 IST

    private static ColdStorageUnit Fridge() => new() { Code = "F1", Name = "OP pharmacy fridge", MinCelsius = 2, MaxCelsius = 8 };

    private static TemperatureReading At(ColdStorageUnit unit, int minutes, decimal celsius, TemperatureSource source = TemperatureSource.Manual) =>
        TemperatureReading.For(unit, Noon.AddMinutes(minutes), celsius, source, Noon.AddMinutes(minutes));

    [Theory]
    [InlineData(2.0, false)]
    [InlineData(8.0, false)]
    [InlineData(8.04, false)] // read to one decimal: 8.0
    [InlineData(8.1, true)]
    [InlineData(1.9, true)]
    [InlineData(-0.5, true)]
    public void A_reading_is_out_of_range_beyond_the_units_limits_at_one_decimal(double celsius, bool outOfRange) =>
        At(Fridge(), 0, ExactDecimal.From(celsius)).OutOfRange.ShouldBe(outOfRange);

    [Fact]
    public void An_excursion_opens_once_widens_and_closes_at_the_first_reading_back_in_range()
    {
        var unit = Fridge();
        unit.Record(At(unit, 0, 5), null).ShouldBeNull();

        var excursion = unit.Record(At(unit, 10, 9.5m), null).ShouldNotBeNull();
        unit.OpenExcursionId.ShouldBe(excursion.Id);
        unit.Record(At(unit, 20, 11.2m), excursion).ShouldBeNull("the same excursion, not a second alert");
        (excursion.HighestCelsius, excursion.ReadingsOutOfRange, excursion.IsOpen).ShouldBe((11.2m, 2, true));
        excursion.ExtremeWords().ShouldBe("up to 11.2 °C");

        unit.Record(At(unit, 30, 6), excursion).ShouldBeNull();
        (excursion.IsOpen, excursion.EndedAt, unit.OpenExcursionId).ShouldBe((false, Noon.AddMinutes(30), (Guid?)null));
    }

    [Fact]
    public void A_late_logger_reading_is_kept_but_moves_nothing()
    {
        var unit = Fridge();
        unit.Record(At(unit, 60, 5, TemperatureSource.Logger), null);
        unit.Record(At(unit, 30, 12, TemperatureSource.Logger), null).ShouldBeNull("older than the last reading: no excursion opened now");
        (unit.LastCelsius, unit.LastReadingAt).ShouldBe((5m, Noon.AddMinutes(60)));
    }

    [Fact]
    public void A_unit_back_in_use_starts_clean_and_keeps_what_was_read_while_it_was_out_of_use_marked_holding_nothing()
    {
        var unit = Fridge();
        unit.Record(At(unit, 0, 5), null);
        var excursion = unit.Record(At(unit, 10, 11), null).ShouldNotBeNull();
        unit.TakeOutOfUse(excursion, "Compressor failed; stock moved to the IP pharmacy fridge", null, "Ravi", Noon.AddMinutes(60)).IsSuccess.ShouldBeTrue();

        unit.PutBackInUse(Noon.AddMinutes(300));

        (unit.IsActive, unit.OpenExcursionId, unit.OutOfUseFrom, unit.OutOfUseUntil)
            .ShouldBe((true, (Guid?)null, (DateTimeOffset?)Noon.AddMinutes(60), (DateTimeOffset?)Noon.AddMinutes(300)));
        new[] { 59, 60, 299, 300 }.Select(m => unit.WasOutOfUseAt(Noon.AddMinutes(m))).ShouldBe([false, true, true, false]);

        // What the logger kept from before the unit was taken out of use is a reading sent late: it moves nothing, and is no
        // new excursion over the one that ended then (the service folds it into that one, which covers it).
        var kept = At(unit, 30, 12, TemperatureSource.Logger);
        kept.WhileOutOfUse.ShouldBeFalse();
        unit.Record(kept, null).ShouldBeNull();
        (unit.LastReadingAt, unit.LastCelsius, unit.OpenExcursionId).ShouldBe(((DateTimeOffset?)Noon.AddMinutes(10), (decimal?)11m, (Guid?)null));
        unit.IsMissedExcursion(kept, null).ShouldBeTrue();
        excursion.Covers(kept.TakenAt).ShouldBeTrue();

        // What it kept from while the unit was out of use is marked so: no excursion, missed or live, and the unit's last
        // reading stays as it was; only its logger is heard from.
        var meanwhile = At(unit, 120, 26, TemperatureSource.Logger);
        meanwhile.WhileOutOfUse.ShouldBeTrue();
        unit.Record(meanwhile, null).ShouldBeNull();
        unit.IsMissedExcursion(meanwhile, null).ShouldBeFalse();
        (unit.LastReadingAt, unit.LastLoggerReadingAt).ShouldBe(((DateTimeOffset?)Noon.AddMinutes(10), (DateTimeOffset?)Noon.AddMinutes(120)));

        // Back in use, its next reading out of range opens a new excursion.
        var next = unit.Record(At(unit, 310, 9), null).ShouldNotBeNull();
        (next.Id == excursion.Id, unit.OpenExcursionId).ShouldBe((false, (Guid?)next.Id));
    }

    [Fact]
    public void Out_of_use_a_reading_taken_before_is_one_sent_late_and_one_taken_since_is_marked_and_moves_nothing()
    {
        var unit = Fridge();
        unit.Record(At(unit, 0, 5), null);
        unit.TakeOutOfUse(null, "Defrosting; stock moved to the IP pharmacy fridge", null, "Ravi", Noon.AddMinutes(60)).IsSuccess.ShouldBeTrue();

        // A night reading entered at handover, from before it went out of use and out of range: an excursion nobody knew of.
        var before = At(unit, 30, 25);
        before.WhileOutOfUse.ShouldBeFalse();
        unit.Record(before, null).ShouldBeNull();
        unit.IsMissedExcursion(before, null).ShouldBeTrue();

        // One read since, out of use: kept, marked, and no excursion, live or missed.
        var since = At(unit, 90, 25);
        since.WhileOutOfUse.ShouldBeTrue();
        unit.Record(since, null).ShouldBeNull();
        unit.IsMissedExcursion(since, null).ShouldBeFalse();
        (unit.LastReadingAt, unit.LastCelsius, unit.OpenExcursionId).ShouldBe(((DateTimeOffset?)Noon, (decimal?)5m, (Guid?)null));
    }

    [Fact]
    public void A_unit_goes_out_of_use_only_with_a_reason_even_with_no_excursion_open_and_keeps_when_it_first_did()
    {
        var unit = Fridge();
        unit.TakeOutOfUse(null, null, null, "Ravi", Noon).Error!.Fields!.ShouldContainKey("outOfUseReason");
        unit.TakeOutOfUse(null, "  broken  ", null, "Ravi", Noon).Error!.Message.ShouldContain("Move its stock to a working unit first");
        unit.IsActive.ShouldBeTrue("nothing changes without the reason");

        unit.TakeOutOfUse(null, "Defrosting; stock moved to the IP pharmacy fridge", null, "Ravi", Noon).IsSuccess.ShouldBeTrue();
        unit.TakeOutOfUse(null, null, null, "Ravi", Noon.AddHours(1)).IsSuccess.ShouldBeTrue("saved again while out of use, it needs no reason");

        (unit.IsActive, unit.OutOfUseFrom, unit.OutOfUseUntil).ShouldBe((false, (DateTimeOffset?)Noon, (DateTimeOffset?)null));
        unit.WasOutOfUseAt(Noon.AddDays(3)).ShouldBeTrue("still out of use");
        var other = Fridge();
        var elsewhere = other.Record(At(other, 0, 11), null).ShouldNotBeNull();
        Should.Throw<ArgumentException>(() => unit.TakeOutOfUse(elsewhere, "Compressor failed; stock moved", null, "Ravi", Noon));
    }

    [Fact]
    public void A_check_is_excused_only_when_the_unit_was_out_of_use_for_most_of_its_window_or_at_its_end()
    {
        var unit = Fridge();
        unit.TakeOutOfUse(null, "Defrosting; stock moved to the IP pharmacy fridge", null, "Ravi", Noon).IsSuccess.ShouldBeTrue();
        unit.PutBackInUse(Noon.AddHours(5));

        unit.IsExcusedFromCheck(Noon.AddHours(-2), Noon.AddMinutes(1)).ShouldBeTrue("out of use at its end");
        unit.IsExcusedFromCheck(Noon.AddHours(1), Noon.AddHours(6)).ShouldBeTrue("out of use for four of its five hours");
        unit.IsExcusedFromCheck(Noon.AddHours(4), Noon.AddHours(9)).ShouldBeFalse("back in use for most of it and at its end: the first check after counts");
        unit.IsExcusedFromCheck(Noon.AddHours(-5), Noon).ShouldBeFalse("it ended as the unit went out of use");
        unit.IsExcusedFromCheck(Noon.AddHours(5), Noon.AddHours(10)).ShouldBeFalse("it began as the unit came back");
        Fridge().IsExcusedFromCheck(Noon, Noon.AddHours(5)).ShouldBeFalse("never out of use");

        // Out of use for a minute at the start of a window, in use at its end: held to it.
        var brief = Fridge();
        brief.TakeOutOfUse(null, "Door seal checked; stock left in place", null, "Ravi", Noon).IsSuccess.ShouldBeTrue();
        brief.PutBackInUse(Noon.AddMinutes(1));
        brief.IsExcusedFromCheck(Noon, Noon.AddHours(5)).ShouldBeFalse();

        // Still out of use at the end of the window it went out of use in: excused.
        var still = Fridge();
        still.TakeOutOfUse(null, "Compressor failed; stock moved to the IP fridge", null, "Ravi", Noon.AddHours(4)).IsSuccess.ShouldBeTrue();
        still.IsExcusedFromCheck(Noon, Noon.AddHours(5)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Compressor failed; stock moved to the IP pharmacy fridge", true)]
    [InlineData("Compressor failed\u0007", false)]
    public void The_reason_a_unit_goes_out_of_use_is_safe_text(string? reason, bool valid) =>
        new SaveColdStorageUnitRequestValidator()
            .Validate(new SaveColdStorageUnitRequest(Guid.NewGuid(), "F1", "Fridge", ColdUnitKind.Refrigerator, null, null, false, 1, reason))
            .IsValid.ShouldBe(valid);

    [Fact]
    public void Freezing_is_an_excursion_too()
    {
        var unit = Fridge();
        var excursion = unit.Record(At(unit, 0, -1), null).ShouldNotBeNull();
        excursion.ExtremeWords().ShouldBe("down to -1 °C");
    }

    [Fact]
    public void The_default_range_follows_the_kind_and_a_range_must_be_sensible()
    {
        ColdStorageUnit.DefaultRange(ColdUnitKind.Refrigerator).ShouldBe((2m, 8m));
        ColdStorageUnit.DefaultRange(ColdUnitKind.Freezer).ShouldBe((-25m, -15m));
        new ColdStorageUnit { MinCelsius = 8, MaxCelsius = 2 }.Validate().IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData(5, 59, null)]
    [InlineData(6, 0, ColdChainSlot.Morning)]
    [InlineData(10, 59, ColdChainSlot.Morning)]
    [InlineData(11, 0, null)]
    [InlineData(16, 0, ColdChainSlot.Evening)]
    [InlineData(20, 59, ColdChainSlot.Evening)]
    [InlineData(21, 0, null)]
    public void A_manual_reading_counts_for_the_check_whose_window_it_falls_in(int hour, int minute, ColdChainSlot? slot) =>
        ColdChainSchedule.SlotOf(new TimeOnly(hour, minute)).ShouldBe(slot);

    [Fact]
    public void The_checks_that_ended_between_two_times_are_listed_oldest_first()
    {
        // From 10:00 IST to 21:30 IST: the morning check ended at 11:00, the evening one at 21:00.
        var from = new DateTimeOffset(2026, 11, 8, 4, 30, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 11, 8, 16, 0, 0, TimeSpan.Zero);
        ColdChainSchedule.EndedBetween(from, to).Select(w => (w.Date, w.Slot)).ToList()
            .ShouldBe([(new DateOnly(2026, 11, 8), ColdChainSlot.Morning), (new DateOnly(2026, 11, 8), ColdChainSlot.Evening)]);
        ColdChainSchedule.EndedBetween(to, to.AddMinutes(10)).ShouldBeEmpty();
    }

    [Fact]
    public void A_logger_key_names_its_unit_and_is_checked_against_its_hash()
    {
        var unit = Fridge();
        var key = unit.IssueLoggerKey(Noon);
        ColdChainLoggerKeys.TryGetUnitId(key, out var unitId).ShouldBeTrue();
        unitId.ShouldBe(unit.Id);
        unit.AcceptsLogger(key).ShouldBeTrue();
        unit.AcceptsLogger(key + "x").ShouldBeFalse();
        unit.LoggerKeyHash.ShouldNotBe(key, "only the hash is kept");

        var replaced = unit.IssueLoggerKey(Noon);
        unit.AcceptsLogger(key).ShouldBeFalse("a new key stops the old one");
        unit.AcceptsLogger(replaced).ShouldBeTrue();

        // Out of use, the unit keeps its key: what its logger kept from before, and reads since, still comes in.
        unit.TakeOutOfUse(null, "Compressor failed; stock moved to the IP fridge", null, "Ravi", Noon).IsSuccess.ShouldBeTrue();
        unit.AcceptsLogger(replaced).ShouldBeTrue();
        unit.RevokeLoggerKey();
        unit.AcceptsLogger(replaced).ShouldBeFalse();
    }
}
