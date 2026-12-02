using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Gratuity counts the part of a year after the last completed year as a year when it is more than six calendar months
/// (Payment of Gratuity Act 1972 s.4(2); Code on Social Security 2020 s.53(2)), not more than 182 days: six months run from
/// 181 to 184 days, depending on which months they are.
/// </summary>
public sealed class GratuityPartYearTests
{
    [Fact]
    public void Exactly_six_calendar_months_after_the_last_anniversary_is_not_more_than_six_months()
    {
        // Joined 15 Aug 2019, left 14 Feb 2026: six years to 14 Aug 2025, then 15 Aug 2025 to 14 Feb 2026, exactly six months
        // though 184 days. On ₹30,000: 30,000 × 15/26 × 6 = ₹1,03,846.15. Counted as seven years it was ₹1,21,153.85, ₹17,307.70 too
        // much.
        var g = Gratuity.Compute(new DateOnly(2019, 8, 15), new DateOnly(2026, 2, 14), 30_000, SeparationReason.Resignation, false);

        (g.CompletedYears, g.RemainderDays, g.QualifyingYears, g.Amount).ShouldBe((6, 184, 6, 103_846.15m));
    }

    [Fact]
    public void Six_months_and_a_day_count_as_a_year_though_they_are_only_182_days()
    {
        // Joined 1 Jan 2019, left 1 Jul 2025: six years to 31 Dec 2024, then 1 Jan to 1 Jul 2025, six months and a day (182
        // days, January to June being 181). On ₹26,000: 26,000 × 15/26 × 7 = ₹1,05,000, not six years' ₹90,000.
        var g = Gratuity.Compute(new DateOnly(2019, 1, 1), new DateOnly(2025, 7, 1), 26_000, SeparationReason.Resignation, false);

        (g.CompletedYears, g.RemainderDays, g.QualifyingYears, g.Amount).ShouldBe((6, 182, 7, 105_000m));
    }

    [Fact]
    public void Exactly_six_months_from_january_do_not_count()
    {
        // Left 30 Jun 2025: 1 Jan to 30 Jun is six months exactly, not more: six years, ₹90,000.
        var g = Gratuity.Compute(new DateOnly(2019, 1, 1), new DateOnly(2025, 6, 30), 26_000, SeparationReason.Resignation, false);

        (g.RemainderDays, g.QualifyingYears, g.Amount).ShouldBe((181, 6, 90_000m));
    }

    [Fact]
    public void A_part_year_starting_at_a_month_end_runs_six_months_to_the_matching_month_end()
    {
        // Joined 31 Aug 2018: the seventh year starts on 31 Aug 2024, and six months from it run to 27 Feb 2025 (the month end
        // the 31st becomes in February). Leaving on 27 Feb is six months exactly; leaving on 28 Feb (182 days) is more.
        Gratuity.Compute(new DateOnly(2018, 8, 31), new DateOnly(2025, 2, 27), 26_000, SeparationReason.Resignation, false).QualifyingYears.ShouldBe(6);
        Gratuity.Compute(new DateOnly(2018, 8, 31), new DateOnly(2025, 2, 28), 26_000, SeparationReason.Resignation, false).QualifyingYears.ShouldBe(7);
    }
}
