using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

public sealed class BedDayCalculatorTests
{
    private static readonly Guid General = Guid.NewGuid();
    private static readonly Guid Icu = Guid.NewGuid();
    private static readonly Guid GeneralWard = Guid.NewGuid();
    private static readonly Guid IcuWard = Guid.NewGuid();

    private static DateTimeOffset At(int day, int hour, int minute = 0) => IndiaClock.AtLocal(new DateOnly(2026, 9, day), new TimeOnly(hour, minute));

    private static DateOnly Day(int day) => new(2026, 9, day);

    private static IReadOnlyList<BedStay> InGeneral(DateTimeOffset from) => [new BedStay(from, null, General, GeneralWard)];

    [Fact]
    public void Midnight_census_charges_each_midnight_spent_in_a_bed()
    {
        var days = BedDayCalculator.DueDays(At(20, 10), null, InGeneral(At(20, 10)), At(23, 9), BedDayPolicy.MidnightCensus);

        days.Select(d => d.Date).ShouldBe([Day(20), Day(21), Day(22)]);
        days.ShouldAllBe(d => d.BedServiceItemId == General);
    }

    [Fact]
    public void Midnight_census_does_not_charge_the_current_day_before_midnight() =>
        BedDayCalculator.DueDays(At(20, 10), null, InGeneral(At(20, 10)), At(20, 23, 59), BedDayPolicy.MidnightCensus).ShouldBeEmpty();

    [Fact]
    public void A_stay_that_crosses_no_midnight_is_charged_one_day_once_it_ends()
    {
        var days = BedDayCalculator.DueDays(At(20, 10), At(20, 18), InGeneral(At(20, 10)), At(20, 19), BedDayPolicy.MidnightCensus);

        days.Select(d => d.Date).ShouldBe([Day(20)]);
    }

    [Fact]
    public void Discharge_the_next_morning_charges_the_night_only()
    {
        var days = BedDayCalculator.DueDays(At(20, 10), At(21, 9), InGeneral(At(20, 10)), At(21, 10), BedDayPolicy.MidnightCensus);

        days.Select(d => d.Date).ShouldBe([Day(20)]);
    }

    [Fact]
    public void The_bed_occupied_at_midnight_decides_the_bed_class()
    {
        IReadOnlyList<BedStay> stays =
        [
            new(At(20, 10), At(21, 20), General, GeneralWard),
            new(At(21, 20), null, Icu, IcuWard),
        ];

        var days = BedDayCalculator.DueDays(At(20, 10), null, stays, At(23, 1), BedDayPolicy.MidnightCensus);

        days.Select(d => (d.Date, d.BedServiceItemId)).ShouldBe([(Day(20), (Guid?)General), (Day(21), Icu), (Day(22), Icu)]);
        days.Last().WardId.ShouldBe(IcuWard);
    }

    [Fact]
    public void A_transfer_exactly_at_midnight_charges_the_old_bed_for_the_night_before()
    {
        IReadOnlyList<BedStay> stays =
        [
            new(At(20, 10), At(21, 0), General, GeneralWard),
            new(At(21, 0), null, Icu, IcuWard),
        ];

        var days = BedDayCalculator.DueDays(At(20, 10), null, stays, At(22, 1), BedDayPolicy.MidnightCensus);

        days.Select(d => d.BedServiceItemId).ShouldBe([General, Icu]);
    }

    [Fact]
    public void Calendar_day_policy_charges_every_day_touched_by_the_stay()
    {
        var days = BedDayCalculator.DueDays(At(20, 10), At(22, 9), InGeneral(At(20, 10)), At(22, 10), BedDayPolicy.CalendarDay);

        days.Select(d => d.Date).ShouldBe([Day(20), Day(21), Day(22)]);
    }

    [Fact]
    public void Calendar_day_policy_charges_a_running_stays_day_once_it_has_ended()
    {
        BedDayCalculator.DueDays(At(20, 10), null, InGeneral(At(20, 10)), At(20, 11), BedDayPolicy.CalendarDay).ShouldBeEmpty();
        BedDayCalculator.DueDays(At(20, 10), null, InGeneral(At(20, 10)), At(21, 0, 15), BedDayPolicy.CalendarDay)
            .Select(d => d.Date).ShouldBe([Day(20)]);
    }

    [Fact]
    public void Calendar_day_policy_prices_a_day_at_the_bed_the_patient_ended_it_in()
    {
        // In the general ward at 10:00, stepped up to the ICU at 15:00 (IP-5, review of 2 December 2026): the hourly job that
        // ran at 11:00 charged nothing, and the day is the ICU's once it ends.
        IReadOnlyList<BedStay> stays =
        [
            new(At(20, 10), At(20, 15), General, GeneralWard),
            new(At(20, 15), null, Icu, IcuWard, IsCriticalCare: true),
        ];

        BedDayCalculator.DueDays(At(20, 10), null, stays, At(20, 11), BedDayPolicy.CalendarDay).ShouldBeEmpty();
        var days = BedDayCalculator.DueDays(At(20, 10), null, stays, At(21, 1), BedDayPolicy.CalendarDay);

        days.Select(d => (d.Date, d.BedServiceItemId, d.IsCriticalCare)).ShouldBe([(Day(20), (Guid?)Icu, true)]);
    }

    [Fact]
    public void Calendar_day_policy_charges_the_last_part_day_as_the_stay_ends() =>
        BedDayCalculator.DueDays(At(20, 10), At(21, 9), InGeneral(At(20, 10)), At(21, 9), BedDayPolicy.CalendarDay)
            .Select(d => d.Date).ShouldBe([Day(20), Day(21)]);

    [Fact]
    public void Nothing_is_due_before_the_admission() =>
        BedDayCalculator.DueDays(At(20, 10), null, InGeneral(At(20, 10)), At(20, 9), BedDayPolicy.CalendarDay).ShouldBeEmpty();

    [Fact]
    public void A_ward_without_a_bed_tariff_yields_days_without_a_service_item()
    {
        IReadOnlyList<BedStay> stays = [new(At(20, 10), null, null, GeneralWard)];

        var days = BedDayCalculator.DueDays(At(20, 10), null, stays, At(22, 1), BedDayPolicy.MidnightCensus);

        days.Count.ShouldBe(2);
        days.ShouldAllBe(d => d.BedServiceItemId == null);
    }

    [Fact]
    public void Daily_charge_keys_are_admission_and_date()
    {
        var admissionId = Guid.Parse("0199a7d2-3c4f-7a10-9d2e-6b1f0c8e4a55");

        DailyChargeKeys.For(admissionId, new DateOnly(2026, 9, 5)).ShouldBe("0199a7d2-3c4f-7a10-9d2e-6b1f0c8e4a55:2026-09-05");
    }

    [Fact]
    public void A_day_charged_again_has_a_key_of_its_own_and_its_revision_is_read_back()
    {
        var admissionId = Guid.Parse("0199a7d2-3c4f-7a10-9d2e-6b1f0c8e4a55");
        var day = new DateOnly(2026, 9, 5);

        DailyChargeKeys.For(admissionId, day, revision: 1).ShouldBe(DailyChargeKeys.For(admissionId, day));
        DailyChargeKeys.For(admissionId, day, revision: 2).ShouldBe("0199a7d2-3c4f-7a10-9d2e-6b1f0c8e4a55:2026-09-05:2");
        DailyChargeKeys.RevisionOf(DailyChargeKeys.For(admissionId, day)).ShouldBe(1);
        DailyChargeKeys.RevisionOf(DailyChargeKeys.For(admissionId, day, revision: 3)).ShouldBe(3);
        DailyChargeKeys.For(admissionId, day, revision: 99).Length.ShouldBeLessThanOrEqualTo(64, "the ledger's column holds 64 characters");

        // A day on a finalized bill is credited under a key of its own, made from the day's.
        DailyChargeKeys.CreditOf(DailyChargeKeys.For(admissionId, day, revision: 2)).ShouldBe("0199a7d2-3c4f-7a10-9d2e-6b1f0c8e4a55:2026-09-05:2:credit");
        DailyChargeKeys.CreditOf(DailyChargeKeys.For(admissionId, day, revision: 99)).Length.ShouldBeLessThanOrEqualTo(64);
    }

    [Fact]
    public void Daily_charge_keys_do_not_depend_on_the_server_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            DailyChargeKeys.For(Guid.Empty, new DateOnly(2026, 9, 5)).ShouldEndWith(":2026-09-05");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Bed_and_nursing_charges_of_a_day_use_different_sources()
    {
        DailyChargeKeys.SourceFor(DailyChargeKind.Bed).ShouldBe("inpatient.bed");
        DailyChargeKeys.SourceFor(DailyChargeKind.Nursing).ShouldBe("inpatient.nursing");
        DailyChargeKeys.ConsultantVisitSource.ShouldBe("inpatient.visit");
    }
}
