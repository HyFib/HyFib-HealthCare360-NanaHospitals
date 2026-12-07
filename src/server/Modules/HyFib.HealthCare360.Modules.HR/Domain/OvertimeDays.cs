namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// The attendance day an overtime request is read on. The form asks for the day the overtime starts, but the reader gives a punch to
/// the day whose punch window holds it (<see cref="PunchAllocator"/>): a night's window runs six hours past its end, so OT-In at 6:30
/// on 2 November after the night of 1 November is on 1 November's attendance, with the night. A request is read where its OT-In
/// would be: on the day before when that day's window holds the moment the overtime starts, else on its own day. Only the day
/// before can reach into the day: a day without a shift owns its own calendar day and nothing after it.
/// </summary>
public static class OvertimeDays
{
    /// <param name="workDate">The day the overtime starts, as it was asked for.</param>
    /// <param name="start">When it starts on that day.</param>
    /// <param name="shiftBefore">The shift the day before was worked out on, if any (the attendance day's own).</param>
    /// <param name="shiftOn">The shift <paramref name="workDate"/> was worked out on, if any: where the two windows meet depends on it.</param>
    public static DateOnly AttendanceDate(DateOnly workDate, TimeOnly start, ShiftTimes? shiftBefore, ShiftTimes? shiftOn)
    {
        if (shiftBefore is null)
        {
            return workDate;
        }

        var before = workDate.AddDays(-1);
        var window = PunchAllocator.BuildWindows([new AttendanceDayPlan(before, shiftBefore), new AttendanceDayPlan(workDate, shiftOn)])[0];
        var startsAt = workDate.ToDateTime(start);
        return startsAt >= window.From && startsAt < window.To ? before : workDate;
    }
}
