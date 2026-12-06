using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>A rotation (ROS-05) gives each of its members one step a day, from a step of their own, round and round.</summary>
public sealed class RotationGeneratorTests
{
    private static readonly DateOnly Day = new(2026, 10, 5);
    private static readonly Guid Priya = Guid.NewGuid();
    private static readonly Guid Kavya = Guid.NewGuid();
    private static readonly string[] Steps = ["MOR", "MOR", "EVE", "NGT", "OFF"];

    private static string[] CodesOf(IEnumerable<RotationCell> cells, Guid employee) => [.. cells.Where(c => c.EmployeeId == employee).OrderBy(c => c.Date).Select(c => c.Code)];

    [Fact]
    public void Each_day_is_the_next_step_and_the_pattern_starts_again_after_the_last()
    {
        var cells = RotationGenerator.Generate(Steps, [new RotationMember(Priya, 0)], Day, Day, Day.AddDays(6));

        CodesOf(cells, Priya).ShouldBe(["MOR", "MOR", "EVE", "NGT", "OFF", "MOR", "MOR"]);
        cells.Select(c => c.Date).ShouldBe(Enumerable.Range(0, 7).Select(Day.AddDays));
    }

    [Fact]
    public void Members_starting_at_different_steps_are_staggered()
    {
        var cells = RotationGenerator.Generate(Steps, [new RotationMember(Priya, 0), new RotationMember(Kavya, 2)], Day, Day, Day.AddDays(2));

        CodesOf(cells, Priya).ShouldBe(["MOR", "MOR", "EVE"]);
        CodesOf(cells, Kavya).ShouldBe(["EVE", "NGT", "OFF"]);
    }

    [Fact]
    public void Days_after_the_anchor_continue_where_the_pattern_would_be()
    {
        // Filling from the third day on: the rotation is where it would have been had it started on the anchor.
        var cells = RotationGenerator.Generate(Steps, [new RotationMember(Priya, 0)], Day, Day.AddDays(2), Day.AddDays(3));

        CodesOf(cells, Priya).ShouldBe(["EVE", "NGT"]);
    }

    [Fact]
    public void Days_before_the_anchor_count_back_round_the_pattern()
    {
        var cells = RotationGenerator.Generate(Steps, [new RotationMember(Priya, 0)], Day, Day.AddDays(-2), Day.AddDays(-1));

        CodesOf(cells, Priya).ShouldBe(["NGT", "OFF"]);
    }

    [Fact]
    public void Off_is_a_week_off()
    {
        var cells = RotationGenerator.Generate(Steps, [new RotationMember(Priya, 4)], Day, Day, Day.AddDays(1));

        cells.Select(c => c.IsOff).ShouldBe([true, false]);
    }

    [Fact]
    public void A_member_listed_twice_is_rostered_once()
    {
        RotationGenerator.Generate(Steps, [new RotationMember(Priya, 0), new RotationMember(Priya, 3)], Day, Day, Day).ShouldHaveSingleItem().Code.ShouldBe("MOR");
    }

    [Fact]
    public void A_start_step_past_the_end_wraps_round()
    {
        RotationGenerator.Generate(Steps, [new RotationMember(Priya, 7)], Day, Day, Day).ShouldHaveSingleItem().Code.ShouldBe("EVE");
    }

    [Fact]
    public void Steps_are_stored_in_capitals()
    {
        RotationGenerator.Normalize(" ngt ").ShouldBe("NGT");
    }

    [Theory]
    [InlineData("MOR,EVE,OFF", true)]
    [InlineData("", false)]
    [InlineData("MOR,<b>,OFF", false)]
    [InlineData("MOR, ,OFF", false)]
    public void A_rotation_has_steps_of_shift_codes(string steps, bool valid)
    {
        var request = new SaveRotationPatternRequest("Ward rotation", steps.Length == 0 ? [] : steps.Split(','));

        new SaveRotationPatternRequestValidator().Validate(request).IsValid.ShouldBe(valid);
    }

    [Fact]
    public void A_rotation_has_at_most_eight_weeks_of_steps()
    {
        new SaveRotationPatternRequestValidator().Validate(new SaveRotationPatternRequest("Long", [.. Enumerable.Repeat("MOR", RotationPattern.MaxSteps + 1)]))
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_rotation_is_applied_to_at_most_a_hundred_staff_each_from_a_step_of_the_pattern()
    {
        var validator = new ApplyRotationRequestValidator();

        validator.Validate(new ApplyRotationRequest(Guid.NewGuid(), [new RotationMemberInput(Priya, 0)])).IsValid.ShouldBeTrue();
        validator.Validate(new ApplyRotationRequest(Guid.NewGuid(), [new RotationMemberInput(Priya, -1)])).IsValid.ShouldBeFalse();
        validator.Validate(new ApplyRotationRequest(Guid.NewGuid(), [])).IsValid.ShouldBeFalse();
        validator.Validate(new ApplyRotationRequest(Guid.NewGuid(), [.. Enumerable.Range(0, 101).Select(_ => new RotationMemberInput(Guid.NewGuid(), 0))]))
            .IsValid.ShouldBeFalse();
        validator.Validate(new ApplyRotationRequest(Guid.NewGuid(), [new RotationMemberInput(Priya, 0)], Day, Day.AddDays(-1))).IsValid.ShouldBeFalse();
    }
}
