using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Loss of pay by the hour: the minutes short of the schedule at the month's pay over the standard monthly hours, as the days of
/// loss of pay the payroll calculator takes. At the default 208 hours a standard day is 480 minutes, and September has 30 days,
/// so a minute short costs 30 ÷ (208 × 60) of a day.
/// </summary>
public sealed class HourlyLopCalculatorTests
{
    private const int Year = 2026;
    private const int September = 9;
    private static readonly DateOnly LongAgo = new(2020, 1, 1);

    private static List<AttendanceLopDay> Present(DateOnly from, DateOnly to)
    {
        var days = new List<AttendanceLopDay>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            days.Add(new AttendanceLopDay(d, 0, 0, 0));
        }

        return days;
    }

    private static List<AttendanceLopDay> WholeSeptember() => Present(new DateOnly(Year, 9, 1), new DateOnly(Year, 9, 30));

    private static LopResult Compute(
        IReadOnlyList<AttendanceLopDay> days, DateOnly? joined = null, DateOnly? left = null, bool exempt = false, decimal? lopOverride = null, OvertimeTerms? terms = null) =>
        HourlyLopCalculator.Compute(Year, September, joined ?? LongAgo, left, exempt, days, terms ?? OvertimeTerms.Default, lopOverride);

    [Fact]
    public void Full_attendance_means_no_loss_of_pay()
    {
        Compute(WholeSeptember()).ShouldBe(new LopResult(30, 30, 30, 0, 0));
    }

    [Fact]
    public void An_absent_day_is_its_480_minutes_at_the_hourly_rate()
    {
        // 8 h × 30 days ÷ 208 h = 1.153846… days, kept to four decimals.
        var days = WholeSeptember();
        days[3] = days[3] with { AbsentDays = 1, ShortfallMinutes = 480 };

        var result = Compute(days);

        result.ShouldBe(new LopResult(30, 30, 28.8462m, 1.1538m, 0, ShortfallMinutes: 480));
    }

    [Fact]
    public void Arriving_late_beyond_the_grace_period_loses_the_minutes_missed_where_the_day_basis_loses_nothing()
    {
        // 45 minutes late on a present day: 0.75 h × 30 ÷ 208 = 0.1082 days.
        var days = WholeSeptember();
        days[9] = days[9] with { ShortfallMinutes = 45 };

        var result = Compute(days);

        (result.LopDays, result.PayableDays, result.ShortfallMinutes).ShouldBe((0.1082m, 29.8918m, 45));
        LopCalculator.Compute(Year, September, LongAgo, null, false, days).LopDays.ShouldBe(0m);
    }

    [Fact]
    public void The_minutes_short_of_the_month_are_added_up_before_they_are_rounded()
    {
        // Ten days 9 minutes late are 90 minutes (0.2163 days), not ten times 0.0216.
        var days = WholeSeptember();
        for (var i = 0; i < 10; i++)
        {
            days[i] = days[i] with { ShortfallMinutes = 9 };
        }

        var result = Compute(days);

        (result.LopDays, result.ShortfallMinutes).ShouldBe((0.2163m, 90));
    }

    [Fact]
    public void Days_without_computed_attendance_are_a_standard_day_short_each_and_reported()
    {
        // 1 to 28 September worked out; the 29th and 30th not: 960 minutes, 16 h × 30 ÷ 208 = 2.3077 days.
        var result = Compute(Present(new DateOnly(Year, 9, 1), new DateOnly(Year, 9, 28)));

        result.ShouldBe(new LopResult(30, 30, 27.6923m, 2.3077m, 2, ShortfallMinutes: 960));
    }

    [Fact]
    public void A_day_worked_out_before_hours_short_were_recorded_is_not_charged_and_is_reported_as_stale()
    {
        // Absent that day, but its hours short are not known: not paid in full as no time short, not guessed either.
        var days = WholeSeptember();
        days[4] = days[4] with { AbsentDays = 1, ShortfallMinutes = null };
        days[5] = days[5] with { ShortfallMinutes = null };

        var result = Compute(days);

        result.ShouldBe(new LopResult(30, 30, 30, 0, 0, ShortfallMinutes: 0, StaleAttendanceDays: 2));
    }

    [Fact]
    public void Attendance_exempt_staff_lose_only_their_unpaid_leave_a_standard_day_for_each_day()
    {
        // No daily attendance: only the approved unpaid leave, a day and a half, is 720 minutes, 12 h × 30 ÷ 208 = 1.7308 days.
        IReadOnlyList<AttendanceLopDay> leave =
        [
            new(new DateOnly(Year, 9, 7), 0, 1),
            new(new DateOnly(Year, 9, 8), 0, 0.5m),
        ];

        var result = Compute(leave, exempt: true);

        result.ShouldBe(new LopResult(30, 30, 28.2692m, 1.7308m, 0, ShortfallMinutes: 720));
    }

    [Fact]
    public void A_loss_of_pay_typed_in_for_the_month_wins()
    {
        var result = Compute(Present(new DateOnly(Year, 9, 1), new DateOnly(Year, 9, 20)), lopOverride: 2.5m);

        result.ShouldBe(new LopResult(30, 30, 27.5m, 2.5m, 0, ShortfallMinutes: 0, StaleAttendanceDays: 0));
        Compute(WholeSeptember(), lopOverride: 45m).LopDays.ShouldBe(30m, "Never more than the days employed.");
    }

    [Fact]
    public void Joiners_are_paid_from_their_joining_date_and_lose_at_the_months_rate()
    {
        var joined = new DateOnly(Year, 9, 16);
        var days = Present(joined, new DateOnly(Year, 9, 30));

        Compute(days, joined: joined).ShouldBe(new LopResult(30, 15, 15, 0, 0));

        // Before joining nothing is short; after, an absent day costs what it costs anyone that month.
        days[2] = days[2] with { AbsentDays = 1, ShortfallMinutes = 480 };
        Compute(days, joined: joined).ShouldBe(new LopResult(30, 15, 13.8462m, 1.1538m, 0, ShortfallMinutes: 480));
    }

    [Fact]
    public void Leavers_are_paid_to_their_last_day()
    {
        var left = new DateOnly(Year, 9, 10);

        Compute(Present(new DateOnly(Year, 9, 1), left), left: left).ShouldBe(new LopResult(30, 10, 10, 0, 0));
        Compute([], joined: new DateOnly(Year, 10, 1)).ShouldBe(new LopResult(30, 0, 0, 0, 0), "Not on the rolls in the month.");
    }

    [Fact]
    public void The_loss_of_pay_is_never_more_than_the_days_employed()
    {
        // Joined on the 29th and absent both days: 960 minutes would be 2.3077 days of the month, more than the 2 employed.
        var joined = new DateOnly(Year, 9, 29);
        IReadOnlyList<AttendanceLopDay> absent =
        [
            new(joined, 1, 0, 480),
            new(joined.AddDays(1), 1, 0, 480),
        ];

        Compute(absent, joined: joined).ShouldBe(new LopResult(30, 2, 0, 2, 0, ShortfallMinutes: 960));
    }

    [Fact]
    public void The_standard_hours_of_the_terms_in_force_set_the_rate_and_the_length_of_a_missing_day()
    {
        // 260 h a month: a standard day is 600 minutes, so a missing day is 10 h × 30 ÷ 260 = 1.1538 days, and 45 minutes late 0.0865.
        var terms = OvertimeTerms.Default with { StandardMonthlyHours = 260 };
        var days = Present(new DateOnly(Year, 9, 1), new DateOnly(Year, 9, 29));
        days[0] = days[0] with { ShortfallMinutes = 45 };

        var result = Compute(days, terms: terms);

        (result.LopDays, result.MissingAttendanceDays, result.ShortfallMinutes).ShouldBe((1.2404m, 1, 645));
    }

    [Fact]
    public void The_loss_of_pay_in_rupees_is_within_paise_of_the_hours_short_at_the_hourly_rate()
    {
        // The payroll pays salary × payable days ÷ days in month, so the days must carry enough decimals for the deduction to be
        // the hours short at monthly ÷ 208: on ₹2,00,000 a month, two decimals could be ₹33.33 out, four are at most ₹0.33.
        const decimal monthly = 200_000m;
        for (var minutes = 1; minutes <= 2_000; minutes++)
        {
            var days = WholeSeptember();
            days[0] = days[0] with { ShortfallMinutes = minutes };

            var viaDays = monthly * Compute(days).LopDays / 30;
            var atHourlyRate = monthly / 208 * minutes / 60;

            Math.Abs(viaDays - atHourlyRate).ShouldBeLessThanOrEqualTo(0.34m, $"{minutes} minutes short");
        }
    }
}
