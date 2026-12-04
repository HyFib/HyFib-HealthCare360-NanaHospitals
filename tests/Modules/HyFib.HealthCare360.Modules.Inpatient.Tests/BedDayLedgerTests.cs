using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// The day charges a stay was billed follow the days it owes (IP-3, review of 2 December 2026): a night charged that a stay,
/// ended with an earlier time, no longer owes is reversed; a night charged at the old bed class after a transfer recorded
/// with an earlier time is reversed and charged again at the right one; a day reversed that is due again is charged again;
/// and a running stay's charged days are left alone.
/// </summary>
public sealed class BedDayLedgerTests
{
    private static readonly Guid General = Guid.NewGuid();
    private static readonly Guid Icu = Guid.NewGuid();
    private static readonly Guid Nursing = Guid.NewGuid();
    private static readonly Guid Ward = Guid.NewGuid();

    private static DateOnly Day(int day) => new(2026, 12, day);

    private static BedDay Due(int day, Guid bedClass) => new(Day(day), bedClass, Ward);

    private static LedgerDay Charged(int day, DailyChargeKind kind, Guid item, bool cancelled = false) => new(Day(day), kind, item, cancelled);

    [Fact]
    public void Days_due_and_not_charged_are_posted_bed_and_nursing()
    {
        var plan = BedDayLedger.Plan([Due(1, General), Due(2, General)], [Charged(1, DailyChargeKind.Bed, General), Charged(1, DailyChargeKind.Nursing, Nursing)],
            stayEnded: false, Nursing);

        plan.Select(a => (a.Step, a.Date, a.Kind)).ShouldBe([
            (DayChargeStep.Post, Day(2), DailyChargeKind.Bed),
            (DayChargeStep.Post, Day(2), DailyChargeKind.Nursing),
        ]);
    }

    [Fact]
    public void A_night_the_ended_stay_no_longer_owes_is_reversed_bed_and_nursing()
    {
        // Charged for the 1st and 2nd; the death was then recorded at 23:00 on the 2nd, so the 2nd's census is past the end.
        LedgerDay[] ledger =
        [
            Charged(1, DailyChargeKind.Bed, General), Charged(1, DailyChargeKind.Nursing, Nursing),
            Charged(2, DailyChargeKind.Bed, General), Charged(2, DailyChargeKind.Nursing, Nursing),
        ];

        var plan = BedDayLedger.Plan([Due(1, General)], ledger, stayEnded: true, Nursing);

        plan.Select(a => (a.Step, a.Date, a.Kind, a.Reason)).ShouldBe([
            (DayChargeStep.Reverse, Day(2), DailyChargeKind.Bed, BedDayLedger.NotOwed),
            (DayChargeStep.Reverse, Day(2), DailyChargeKind.Nursing, BedDayLedger.NotOwed),
        ]);
    }

    [Fact]
    public void A_night_the_billing_desk_waived_is_neither_charged_again_nor_reversed()
    {
        // The desk took the 1st's bed charge off the bill; the patient then turns out to have been in the ICU that night, and
        // the stay to have ended before the 2nd's census.
        LedgerDay[] ledger =
        [
            new(Day(1), DailyChargeKind.Bed, General, Cancelled: false, Waived: true), Charged(1, DailyChargeKind.Nursing, Nursing),
            new(Day(2), DailyChargeKind.Bed, General, Cancelled: false, Waived: true), Charged(2, DailyChargeKind.Nursing, Nursing),
        ];

        var plan = BedDayLedger.Plan([Due(1, Icu)], ledger, stayEnded: true, Nursing);

        plan.Select(a => (a.Step, a.Date, a.Kind)).ShouldBe([(DayChargeStep.Reverse, Day(2), DailyChargeKind.Nursing)]);
    }

    [Fact]
    public void A_running_stays_days_charged_and_not_yet_due_are_left()
    {
        var plan = BedDayLedger.Plan([], [Charged(1, DailyChargeKind.Bed, General), Charged(1, DailyChargeKind.Nursing, Nursing)], stayEnded: false, Nursing);

        plan.ShouldBeEmpty();
    }

    [Fact]
    public void A_night_charged_at_the_old_bed_class_is_reversed_and_charged_again_at_the_right_one()
    {
        var plan = BedDayLedger.Plan([Due(1, General), Due(2, Icu)],
            [
                Charged(1, DailyChargeKind.Bed, General), Charged(1, DailyChargeKind.Nursing, Nursing),
                Charged(2, DailyChargeKind.Bed, General), Charged(2, DailyChargeKind.Nursing, Nursing),
            ],
            stayEnded: false, Nursing);

        plan.Select(a => (a.Step, a.Date, a.Kind, a.Day?.BedServiceItemId)).ShouldBe([
            (DayChargeStep.Reverse, Day(2), DailyChargeKind.Bed, (Guid?)Icu),
            (DayChargeStep.ChargeAgain, Day(2), DailyChargeKind.Bed, Icu),
        ]);
    }

    [Fact]
    public void A_day_reversed_that_is_due_again_is_charged_again()
    {
        var plan = BedDayLedger.Plan([Due(1, General)], [Charged(1, DailyChargeKind.Bed, General, cancelled: true), Charged(1, DailyChargeKind.Nursing, Nursing)],
            stayEnded: true, Nursing);

        plan.Select(a => (a.Step, a.Date, a.Kind)).ShouldBe([(DayChargeStep.ChargeAgain, Day(1), DailyChargeKind.Bed)]);
    }

    [Fact]
    public void A_day_with_no_bed_class_charges_no_bed_and_its_charged_bed_is_left()
    {
        var plan = BedDayLedger.Plan([new BedDay(Day(1), null, Ward)], [Charged(1, DailyChargeKind.Bed, General)], stayEnded: true, Nursing);

        plan.Select(a => (a.Step, a.Kind)).ShouldBe([(DayChargeStep.Post, DailyChargeKind.Nursing)]);
    }
}
