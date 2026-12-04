using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The tax rates HC360 carries end with the last financial year written into <see cref="IncomeTaxRates"/> and
/// <see cref="ProfessionalFeeTds"/>. From the first day of a year without them, doctor-fee payouts are refused
/// (tds.year_unknown), employees' declarations, tax computations and Form 16 for the year are refused (tax.year_unknown), and
/// payroll deducts the TDS typed in each salary structure instead of working it out. The first test reads the real calendar
/// on purpose: from 1 February, the day the Union Budget's Finance Bill sets the coming year's rates, it fails until that
/// year is in both tables, so that a release carrying it can reach every hospital before 1 April.
/// </summary>
public sealed class TaxRateYearsTests
{
    [Fact]
    public void The_tax_rates_cover_this_financial_year_and_from_1_February_the_next()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(TimeProvider.System.GetUtcNow(), HospitalTimeZone.Zone).DateTime);

        Missing(today, year => IncomeTaxRates.Find(year) is not null, year => ProfessionalFeeTds.Find(year) is not null).ShouldBeEmpty(
            "Add each year to IncomeTaxRates.Years and ProfessionalFeeTds.Years from the Finance Bill (Union Budget, 1 February), " +
            "naming it in the year's source, and check it against the Finance Act once it is passed");
    }

    [Fact]
    public void The_coming_year_is_asked_for_from_1_February()
    {
        static bool To2026(int year) => year <= 2026;

        Missing(new DateOnly(2027, 1, 31), To2026, To2026).ShouldBeEmpty();
        Missing(new DateOnly(2027, 2, 1), To2026, To2026).ShouldBe([
            "FY 2027-28 starts on 1 April 2027 and is not in IncomeTaxRates.Years (salary TDS, declarations, Form 16) or " +
            "ProfessionalFeeTds.Years (TDS on doctors' fees)",
        ]);
        Missing(new DateOnly(2027, 4, 1), To2026, To2026).ShouldHaveSingleItem().ShouldStartWith("FY 2027-28 starts on 1 April 2027");
        Missing(new DateOnly(2026, 2, 1), To2026, To2026).ShouldBeEmpty();

        // One table short; and a leap year, whose 1 February is 60 days before 1 April, not 59.
        Missing(new DateOnly(2026, 2, 1), To2026, year => year <= 2025).ShouldBe(
            ["FY 2026-27 starts on 1 April 2026 and is not in ProfessionalFeeTds.Years (TDS on doctors' fees)"]);
        Missing(new DateOnly(2028, 1, 31), year => year <= 2027, year => year <= 2027).ShouldBeEmpty();
        Missing(new DateOnly(2028, 2, 1), year => year <= 2027, year => year <= 2027).ShouldHaveSingleItem().ShouldStartWith("FY 2028-29");
    }

    /// <summary>
    /// The financial years whose rates HC360 must carry on <paramref name="today"/> and does not, one line each: the year
    /// <paramref name="today"/> is in, and from 1 February the year that starts on the coming 1 April.
    /// </summary>
    private static List<string> Missing(DateOnly today, Func<int, bool> hasIncomeTax, Func<int, bool> hasProfessionalFeeTds)
    {
        var current = IncomeTaxRates.FinancialYearOf(today);
        int[] asked = today >= new DateOnly(current + 1, 2, 1) ? [current, current + 1] : [current];
        return [.. asked
            .Select(year => (Year: year, Tables: new[]
            {
                hasIncomeTax(year) ? null : "IncomeTaxRates.Years (salary TDS, declarations, Form 16)",
                hasProfessionalFeeTds(year) ? null : "ProfessionalFeeTds.Years (TDS on doctors' fees)",
            }.OfType<string>().ToList()))
            .Where(year => year.Tables.Count > 0)
            .Select(year => $"FY {year.Year}-{(year.Year + 1) % 100:00} starts on 1 April {year.Year} and is not in {string.Join(" or ", year.Tables)}")];
    }
}
