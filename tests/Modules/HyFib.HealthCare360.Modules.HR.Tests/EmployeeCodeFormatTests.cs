using HyFib.HealthCare360.Modules.HR.Seed;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Employee codes are NH00 and three digits (Nana Hospitals, HR requests of 18 December 2026): NH00001 to NH00999, then
/// NH001000. Codes issued before, NHEMP00042, are kept, and the new format never makes one of them again.
/// </summary>
public sealed class EmployeeCodeFormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(5.5));

    [Theory]
    [InlineData(1, "NH00001")]
    [InlineData(42, "NH00042")]
    [InlineData(999, "NH00999")]
    [InlineData(1000, "NH001000")]
    public void Codes_are_the_facility_code_00_and_three_digits(long value, string expected) =>
        NumberFormat.Render(HRNumberSeries.Employee.DefaultFormat, value, "NH", Now).ShouldBe(expected);

    [Fact]
    public void The_format_follows_the_number_rules_and_fits_the_canteen_column()
    {
        var series = HRNumberSeries.Employee;
        NumberFormatRules.FormatProblems(series.DefaultFormat).ShouldBeEmpty();
        NumberFormatRules.LongestNumber(series.DefaultFormat, NumberFormatRules.MaxFacilityCodeLength).Total.ShouldBeLessThanOrEqualTo(series.MaxLength);
    }

    [Fact]
    public void The_new_format_never_makes_a_code_issued_in_the_old_one() =>
        NumberFormatRules.CanMakeSameNumbers(HRNumberSeries.Employee.DefaultFormat, "NH", HrSeeder.EarlierEmployeeFormat, "NH").ShouldBeFalse();

    [Fact]
    public void Moving_a_series_with_codes_issued_from_the_old_format_to_the_new_one_passes_the_administrators_checks()
    {
        var series = HRNumberSeries.Employee;
        var change = new NumberFormatChange
        {
            Series = series,
            Format = series.DefaultFormat,
            ResetPolicy = series.DefaultReset,
            CurrentFormat = HrSeeder.EarlierEmployeeFormat,
            CurrentResetPolicy = series.DefaultReset,
            LastNumber = 45,
            FacilityCount = 1,
            LongestFacilityCode = 2,
            FacilityCode = "NH",
        };

        NumberFormatRules.Check(change).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(" nh00042 ", "NH00042")]
    [InlineData("NH001000", "NH001000")]
    public void New_codes_are_found_as_old_ones_are(string input, string expected) =>
        EmployeeDirectory.NormalizeCode(input).ShouldBe(expected);
}
