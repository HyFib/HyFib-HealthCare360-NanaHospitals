using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

public sealed class ShiftDetectorTests
{
    private static readonly DateOnly Day = new(2026, 11, 2);

    private static readonly ShiftChoice Morning = new(Guid.NewGuid(), new(new TimeOnly(7, 0), new TimeOnly(14, 0), 0, 10, 210, 360, 30));
    private static readonly ShiftChoice Evening = new(Guid.NewGuid(), new(new TimeOnly(14, 0), new TimeOnly(21, 0), 0, 10, 210, 360, 30));
    private static readonly ShiftChoice Night = new(Guid.NewGuid(), new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 270, 540, 30));
    private static readonly ShiftChoice General = new(Guid.NewGuid(), new(new TimeOnly(9, 0), new TimeOnly(17, 0), 30, 10, 225, 420, 30));

    private static readonly ShiftChoice[] Rotation = [Morning, Evening, Night];

    private static DateTime At(int day, int hour, int minute) => Day.AddDays(day).ToDateTime(new TimeOnly(hour, minute));

    private static CalendarDay Working(int day, ShiftChoice? usual = null) => new(Day.AddDays(day), DayKind.Working, usual, IsRostered: false);

    private static List<CalendarDay> Workdays(int count, ShiftChoice? usual = null) => [.. Enumerable.Range(0, count).Select(d => Working(d, usual))];

    private static IReadOnlyList<ShiftChoice?> Shifts(IReadOnlyList<PlannedDay> planned) => [.. planned.Select(p => p.Shift)];

    [Fact]
    public void A_rostered_double_duty_is_planned_on_its_first_shift_with_the_times_combined_and_keeps_the_others()
    {
        var times = new Dictionary<Guid, ShiftTimes> { [Evening.Id] = Evening.Times, [Night.Id] = Night.Times };

        var single = ShiftChoice.Rostered([Night.Id], times);
        var doubled = ShiftChoice.Rostered([Evening.Id, Guid.NewGuid(), Night.Id], times);

        single.ShouldBe(Night);
        doubled.ShouldNotBeNull();
        doubled.Id.ShouldBe(Evening.Id);
        doubled.Times.ShouldBe(ShiftTimes.Combine([Evening.Times, Night.Times]));
        doubled.CombinedWith.ShouldBe([Night.Id]);
        ShiftChoice.Rostered([Guid.NewGuid()], times).ShouldBeNull();
    }

    [Fact]
    public void A_run_of_nights_is_read_as_nights_and_each_keeps_its_morning_out_punch()
    {
        var planned = ShiftDetector.Plan(
            Workdays(4),
            Rotation,
            [At(0, 20, 55), At(1, 7, 5), At(1, 20, 58), At(2, 7, 2), At(2, 21, 1), At(3, 7, 0)]);

        Shifts(planned).ShouldBe([Night, Night, Night, null]);
        planned.Take(3).ShouldAllBe(p => p.IsDetected);
        planned[3].IsDetected.ShouldBeFalse();

        var allocated = PunchAllocator.Allocate([.. planned.Select(p => p.Plan)], [At(0, 20, 55), At(1, 7, 5), At(1, 20, 58), At(2, 7, 2), At(2, 21, 1), At(3, 7, 0)]);
        allocated[Day].ShouldBe([At(0, 20, 55), At(1, 7, 5)]);
        allocated[Day.AddDays(2)].ShouldBe([At(2, 21, 1), At(3, 7, 0)]);
        allocated[Day.AddDays(3)].ShouldBeEmpty();
    }

    [Fact]
    public void A_week_of_mornings_evenings_and_nights_is_read_shift_by_shift()
    {
        var planned = ShiftDetector.Plan(
            Workdays(5),
            Rotation,
            [At(0, 6, 52), At(0, 14, 6), At(1, 13, 55), At(1, 21, 3), At(2, 20, 50), At(3, 7, 4), At(4, 7, 10), At(4, 14, 0)]);

        // Morning, evening, night; the night's out-punch stays with it; a morning after a day of rest.
        Shifts(planned).ShouldBe([Morning, Evening, Night, null, Morning]);
    }

    [Fact]
    public void The_first_day_does_not_begin_with_the_out_punch_of_a_night_before_it()
    {
        // 07:05 on the first day closes a night the planning does not see; the evening's punch is that day's arrival.
        var planned = ShiftDetector.Plan(Workdays(2), Rotation, [At(0, 7, 5), At(0, 20, 55), At(1, 7, 5)]);

        Shifts(planned).ShouldBe([Night, null]);
    }

    [Fact]
    public void An_evening_followed_by_the_next_mornings_shift_stays_an_evening()
    {
        // 21:05 is the evening's out-punch, not a night's in-punch whose out-punch is the morning's arrival.
        var planned = ShiftDetector.Plan(Workdays(2), Rotation, [At(0, 13, 55), At(0, 21, 5), At(1, 6, 55), At(1, 14, 5)]);

        Shifts(planned).ShouldBe([Evening, Morning]);
    }

    [Fact]
    public void A_night_followed_by_an_evening_keeps_its_out_punch_and_the_evening_its_arrival()
    {
        var planned = ShiftDetector.Plan(Workdays(2), Rotation, [At(0, 20, 55), At(1, 7, 5), At(1, 13, 50), At(1, 21, 0)]);

        Shifts(planned).ShouldBe([Night, Evening]);
    }

    [Fact]
    public void A_late_out_punch_after_a_night_does_not_make_the_next_day_a_morning()
    {
        // Relieved late at 08:40 and off the next day: the punch is the night's, and the usual morning shift is not put
        // on the day off, whose window would take it.
        var planned = ShiftDetector.Plan(Workdays(2, usual: Morning), Rotation, [At(0, 21, 0), At(1, 8, 40)]);

        Shifts(planned).ShouldBe([Night, null]);
        PunchAllocator.Allocate([.. planned.Select(p => p.Plan)], [At(0, 21, 0), At(1, 8, 40)])[Day].ShouldBe([At(0, 21, 0), At(1, 8, 40)]);
    }

    [Fact]
    public void A_punch_pressed_twice_is_one_punch()
    {
        // 06:58 and 07:01 close the night; the second press is not the next morning's arrival.
        var planned = ShiftDetector.Plan(Workdays(2), Rotation, [At(0, 20, 57), At(1, 6, 58), At(1, 7, 1)]);

        Shifts(planned).ShouldBe([Night, null]);
    }

    [Fact]
    public void Where_two_shifts_start_as_near_the_arrival_the_departure_decides()
    {
        var mornings = ShiftDetector.Plan([Working(0)], [Morning, General], [At(0, 8, 0), At(0, 14, 5)]);
        var generals = ShiftDetector.Plan([Working(0)], [Morning, General], [At(0, 8, 0), At(0, 17, 5)]);

        mornings[0].Shift.ShouldBe(Morning);
        generals[0].Shift.ShouldBe(General);
    }

    [Fact]
    public void A_punch_far_from_every_shift_start_reads_no_shift()
    {
        var planned = ShiftDetector.Plan([Working(0)], [Morning, Night], [At(0, 12, 30)]);

        planned[0].Shift.ShouldBeNull();
        planned[0].IsDetected.ShouldBeFalse();
    }

    [Fact]
    public void A_day_without_punches_keeps_the_usual_shift()
    {
        var planned = ShiftDetector.Plan(Workdays(2, usual: General), [General, Night], [At(0, 8, 58), At(0, 17, 4)]);

        Shifts(planned).ShouldBe([General, General]);
        planned[0].IsDetected.ShouldBeTrue();
        planned[1].IsDetected.ShouldBeFalse();
    }

    [Fact]
    public void A_rostered_day_is_never_read_from_the_punches()
    {
        var rosteredOff = new CalendarDay(Day, DayKind.WeekOff, null, IsRostered: true);
        var rosteredMorning = new CalendarDay(Day.AddDays(1), DayKind.Working, Morning, IsRostered: true);

        var planned = ShiftDetector.Plan([rosteredOff, rosteredMorning], Rotation, [At(0, 20, 55), At(1, 7, 5), At(1, 21, 0)]);

        Shifts(planned).ShouldBe([null, Morning]);
        planned.ShouldAllBe(p => !p.IsDetected);
    }

    [Fact]
    public void A_shift_read_on_a_holiday_is_work_on_a_day_off()
    {
        var holiday = new CalendarDay(Day, DayKind.Holiday, null, IsRostered: false);

        var planned = ShiftDetector.Plan([holiday, Working(1)], Rotation, [At(0, 20, 55), At(1, 7, 5)]);

        planned[0].ShouldBe(new PlannedDay(Day, DayKind.Holiday, Night, true));
        planned[1].Shift.ShouldBeNull();
    }

    [Fact]
    public void Without_other_shifts_every_day_is_planned_as_the_calendar_says()
    {
        var calendar = Workdays(3, usual: General);

        var planned = ShiftDetector.Plan(calendar, [], [At(0, 20, 55), At(1, 7, 5)]);

        planned.ShouldBe([.. calendar.Select(PlannedDay.From)]);
    }
}
