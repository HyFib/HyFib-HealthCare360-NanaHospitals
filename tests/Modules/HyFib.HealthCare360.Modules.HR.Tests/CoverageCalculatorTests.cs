using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The coverage of a roster against each department's minimum staff per shift and staff category (ROS-04): ICU nights need
/// two nursing staff and one doctor.
/// </summary>
public sealed class CoverageCalculatorTests
{
    private static readonly DateOnly Day = new(2026, 10, 5);
    private static readonly Guid Icu = Guid.NewGuid();
    private static readonly Guid Ward = Guid.NewGuid();
    private static readonly Guid Night = Guid.NewGuid();
    private static readonly Guid Morning = Guid.NewGuid();
    private static readonly Guid NurseA = Guid.NewGuid();
    private static readonly Guid NurseB = Guid.NewGuid();
    private static readonly Guid DoctorC = Guid.NewGuid();

    private static readonly CoverageNeed[] IcuNights = [new(Icu, Night, StaffCategory.Nursing, 2), new(Icu, Night, StaffCategory.Medical, 1)];

    private static readonly HashSet<(Guid, DateOnly)> NoLeave = [];

    private static CoverageDuty Duty(Guid employee, int dayOffset, Guid shift, StaffCategory? category, Guid? department = null) =>
        new(employee, Day.AddDays(dayOffset), shift, department ?? Icu, category);

    [Fact]
    public void A_night_with_two_nurses_and_a_doctor_is_covered()
    {
        CoverageDuty[] duties = [Duty(NurseA, 0, Night, StaffCategory.Nursing), Duty(NurseB, 0, Night, StaffCategory.Nursing), Duty(DoctorC, 0, Night, StaffCategory.Medical)];

        var counts = CoverageCalculator.Count(IcuNights, duties, Day, Day, NoLeave);

        counts.Select(c => (c.Category, c.Required, c.Rostered, c.IsShort))
            .ShouldBe([(StaffCategory.Nursing, 2, 2, false), (StaffCategory.Medical, 1, 1, false)]);
        CoverageCalculator.Gaps(IcuNights, duties, Day, Day, NoLeave).ShouldBeEmpty();
    }

    [Fact]
    public void Every_day_of_the_range_is_counted_and_an_empty_day_is_short_of_everything()
    {
        CoverageDuty[] duties = [Duty(NurseA, 0, Night, StaffCategory.Nursing), Duty(NurseB, 0, Night, StaffCategory.Nursing), Duty(DoctorC, 0, Night, StaffCategory.Medical)];

        var gaps = CoverageCalculator.Gaps(IcuNights, duties, Day, Day.AddDays(1), NoLeave);

        gaps.Select(g => (g.Date, g.Category, g.Rostered)).ShouldBe([(Day.AddDays(1), StaffCategory.Nursing, 0), (Day.AddDays(1), StaffCategory.Medical, 0)]);
    }

    [Fact]
    public void Only_staff_of_the_department_shift_and_category_count()
    {
        CoverageDuty[] duties =
        [
            Duty(NurseA, 0, Night, StaffCategory.Nursing),
            Duty(NurseB, 0, Morning, StaffCategory.Nursing),
            Duty(DoctorC, 0, Night, StaffCategory.Nursing, department: Ward),
            Duty(Guid.NewGuid(), 0, Night, StaffCategory.Support),
            Duty(Guid.NewGuid(), 0, Night, category: null),
        ];

        var nursing = CoverageCalculator.Count(IcuNights, duties, Day, Day, NoLeave).Single(c => c.Category == StaffCategory.Nursing);

        (nursing.Rostered, nursing.IsShort).ShouldBe((1, true));
    }

    [Fact]
    public void Someone_on_approved_leave_that_day_does_not_count()
    {
        CoverageDuty[] duties = [Duty(NurseA, 0, Night, StaffCategory.Nursing), Duty(NurseB, 0, Night, StaffCategory.Nursing)];

        var nursing = CoverageCalculator.Count(IcuNights, duties, Day, Day, new HashSet<(Guid, DateOnly)> { (NurseB, Day) })
            .Single(c => c.Category == StaffCategory.Nursing);

        nursing.Rostered.ShouldBe(1);
    }

    [Fact]
    public void Someone_rostered_twice_on_a_shift_and_day_counts_once()
    {
        CoverageDuty[] duties = [Duty(NurseA, 0, Night, StaffCategory.Nursing), Duty(NurseA, 0, Night, StaffCategory.Nursing)];

        CoverageCalculator.Count(IcuNights, duties, Day, Day, NoLeave).Single(c => c.Category == StaffCategory.Nursing).Rostered.ShouldBe(1);
    }

    [Fact]
    public void Extra_staff_beyond_the_minimum_are_counted_and_not_a_gap()
    {
        CoverageDuty[] duties = [Duty(NurseA, 0, Night, StaffCategory.Nursing), Duty(NurseB, 0, Night, StaffCategory.Nursing), Duty(Guid.NewGuid(), 0, Night, StaffCategory.Nursing)];

        var nursing = CoverageCalculator.Count([IcuNights[0]], duties, Day, Day, NoLeave).ShouldHaveSingleItem();

        (nursing.Rostered, nursing.IsShort).ShouldBe((3, false));
    }

    [Fact]
    public void Without_minimums_there_is_nothing_to_cover()
    {
        CoverageCalculator.Count([], [Duty(NurseA, 0, Night, StaffCategory.Nursing)], Day, Day.AddDays(30), NoLeave).ShouldBeEmpty();
    }
}
