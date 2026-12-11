using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The attendance day an overtime request is read on (<see cref="OvertimeDays"/>): the day whose punch window holds the moment it
/// starts, as the reader's OT-In is given to that day (<see cref="PunchAllocator"/>). A day with a shift owns from four hours
/// before its start to six hours after its end, so overtime asked for the morning after a night shift is on the night's day.
/// </summary>
public sealed class OvertimeDaysTests
{
    private static readonly DateOnly Thursday = new(2026, 11, 26);
    private static readonly DateOnly Friday = new(2026, 11, 27);
    private static readonly ShiftTimes Night = new(new TimeOnly(22, 0), new TimeOnly(6, 0), 30, 10, 240, 420, 30);
    private static readonly ShiftTimes Morning = new(new TimeOnly(8, 0), new TimeOnly(16, 0), 30, 10, 240, 420, 30);
    private static readonly ShiftTimes Evening = new(new TimeOnly(14, 0), new TimeOnly(22, 0), 30, 10, 240, 420, 30);

    private static DateOnly On(TimeOnly start, ShiftTimes? thursday, ShiftTimes? friday = null) =>
        OvertimeDays.AttendanceDate(Friday, start, thursday, friday);

    [Fact]
    public void Overtime_the_morning_after_a_night_shift_is_on_the_nights_day()
    {
        // The night of Thursday ends at 6:00 on Friday; OT-In at 6:30 is on Thursday's attendance, with the night.
        On(new TimeOnly(6, 30), Night).ShouldBe(Thursday);
    }

    [Fact]
    public void The_nights_day_reaches_six_hours_past_its_end_when_the_next_day_has_no_shift()
    {
        On(new TimeOnly(11, 59), Night).ShouldBe(Thursday);
        On(new TimeOnly(12, 0), Night).ShouldBe(Friday);
        On(new TimeOnly(20, 0), Night).ShouldBe(Friday);
    }

    [Fact]
    public void A_shift_the_next_morning_takes_the_hours_after_halfway_between_the_two()
    {
        // The night ends at 6:00 and Friday's shift starts at 8:00: Thursday's day ends at 7:00.
        On(new TimeOnly(6, 30), Night, Morning).ShouldBe(Thursday);
        On(new TimeOnly(7, 0), Night, Morning).ShouldBe(Friday);
    }

    [Fact]
    public void Overtime_past_midnight_after_an_evening_shift_is_on_the_evenings_day()
    {
        // Thursday's 14:00 to 22:00 owns the hours to 4:00 on Friday.
        On(new TimeOnly(0, 30), Evening).ShouldBe(Thursday);
        On(new TimeOnly(4, 0), Evening).ShouldBe(Friday);
    }

    [Fact]
    public void A_day_shift_the_day_before_does_not_reach_into_the_day()
    {
        // Thursday's 8:00 to 16:00 owns the hours to 22:00 on Thursday.
        On(new TimeOnly(0, 30), Morning).ShouldBe(Friday);
        On(new TimeOnly(6, 30), Morning).ShouldBe(Friday);
    }

    [Fact]
    public void Without_a_shift_the_day_before_overtime_is_on_its_own_day()
    {
        // A day not worked out, or one without a shift, owns its calendar day and nothing after it.
        On(new TimeOnly(6, 30), null).ShouldBe(Friday);
        On(new TimeOnly(6, 30), null, Morning).ShouldBe(Friday);
    }
}
