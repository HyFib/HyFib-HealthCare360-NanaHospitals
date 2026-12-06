using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

public sealed class ShiftTallyTests
{
    private static readonly Guid Morning = Guid.NewGuid();
    private static readonly Guid Night = Guid.NewGuid();
    private static readonly Guid OldNight = Guid.NewGuid();

    private static readonly Dictionary<Guid, ShiftTag> Shifts = new()
    {
        [Morning] = new("MOR", IsNight: false),
        [Night] = new("NGT", IsNight: true),
        [OldNight] = new("N12", IsNight: true),
    };

    private static TalliedDay Worked(Guid? shift, decimal present = 1, AttendanceFlags flags = AttendanceFlags.None) =>
        new(shift, present, flags);

    [Fact]
    public void Counts_the_days_worked_on_each_shift_most_first_and_the_night_duties()
    {
        var counts = ShiftTally.Count(
            [
                Worked(Morning), Worked(Night), Worked(Night), Worked(Night), Worked(Morning), Worked(OldNight),
                Worked(Night, present: 0.5m),
            ],
            Shifts);

        counts.NightShifts.ShouldBe(5);
        counts.Shifts.ShouldBe([new ShiftDays("NGT", 4), new ShiftDays("MOR", 2), new ShiftDays("N12", 1)]);
    }

    [Fact]
    public void Leave_absence_and_days_off_are_not_duties_but_a_week_off_worked_is()
    {
        var counts = ShiftTally.Count(
            [
                Worked(Night, present: 0),
                Worked(Morning, present: 0),
                Worked(Night, present: 0, AttendanceFlags.WorkedOnOffDay),
                Worked(null),
                Worked(Guid.NewGuid()),
            ],
            Shifts);

        counts.NightShifts.ShouldBe(1);
        counts.Shifts.ShouldBe([new ShiftDays("NGT", 1)]);
    }

    [Fact]
    public void Shifts_of_the_same_code_are_counted_together_and_ties_go_by_code()
    {
        var recreated = Guid.NewGuid();
        var shifts = new Dictionary<Guid, ShiftTag>(Shifts) { [recreated] = new("MOR", IsNight: false) };

        var counts = ShiftTally.Count([Worked(Night), Worked(Morning), Worked(recreated), Worked(Night)], shifts);

        counts.Shifts.ShouldBe([new ShiftDays("MOR", 2), new ShiftDays("NGT", 2)]);
        ShiftTally.Count([], shifts).ShouldSatisfyAllConditions(c => c.NightShifts.ShouldBe(0), c => c.Shifts.ShouldBeEmpty());
    }

    [Fact]
    public void A_double_duty_is_a_day_on_each_of_its_shifts_and_one_night_duty_whichever_shift_comes_first()
    {
        var evening = Guid.NewGuid();
        var shifts = new Dictionary<Guid, ShiftTag>(Shifts) { [evening] = new("EVE", IsNight: false) };
        static TalliedDay Double(Guid first, Guid other, decimal present = 1) => new(first, present, AttendanceFlags.None, [other]);

        var counts = ShiftTally.Count(
            [
                Double(evening, Night),
                Double(Morning, evening),
                // Two night shifts in one night are one night duty.
                Double(Night, OldNight),
                Double(evening, Night, present: 0),
            ],
            shifts);

        counts.NightShifts.ShouldBe(2);
        counts.Shifts.ShouldBe([new ShiftDays("EVE", 2), new ShiftDays("NGT", 2), new ShiftDays("MOR", 1), new ShiftDays("N12", 1)]);
    }
}
