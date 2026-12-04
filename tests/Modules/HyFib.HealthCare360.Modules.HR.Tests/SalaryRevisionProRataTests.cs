using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// A salary revision from the middle of a month: each structure pays the days it is in force, each pro-rated by its own
/// payable days, instead of the new structure paying the whole month. The contracted gross (ESI coverage, the TDS projection of
/// the months to come) is the new structure's.
/// </summary>
public sealed class SalaryRevisionProRataTests
{
    private static List<SalaryLineInput> Structure(decimal basic, params SalaryLineInput[] extra) =>
    [
        new("BASIC", "Basic Salary", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, basic, 10),
        new("HRA", "House Rent Allowance", SalaryComponentKind.Earning, SalaryCalculationType.PercentOfBasic, 40, 20, WageTreatment.Excluded),
        .. extra,
    ];

    private static PayrollCalculationResult April(IReadOnlyList<StructurePart> parts) =>
        PayrollCalculator.Calculate(new PayrollCalculationInput(2026, 4, 30, parts.Sum(p => p.PayableDays), parts[^1].Lines, [],
            new StatutoryProfile(false, false, false, null), 0, Parts: parts));

    private static CalculatedPayLine Line(PayrollCalculationResult result, string code) => result.Lines.Single(l => l.Code == code);

    [Fact]
    public void A_revision_from_the_16th_pays_each_structure_for_its_own_days()
    {
        // April 2026 has 30 days: ₹20,000 basic to the 15th, ₹30,000 from the 16th, nothing lost. Basic 20,000 × 15/30 +
        // 30,000 × 15/30 = ₹25,000; house rent at 40 % of each: 8,000 × 15/30 + 12,000 × 15/30 = ₹10,000; gross ₹35,000. Before,
        // the new structure paid the whole month: ₹30,000 + ₹12,000 = ₹42,000.
        var result = April([new StructurePart(Structure(20_000), 15), new StructurePart(Structure(30_000), 15)]);

        (Line(result, "BASIC").Amount, Line(result, "BASIC").FullAmount).ShouldBe((25_000m, 30_000m));
        Line(result, "HRA").Amount.ShouldBe(10_000m);
        (result.GrossEarnings, result.StandardGross, result.NetPay).ShouldBe((35_000m, 42_000m, 35_000m));
        result.Lines.Count(l => l.Code == "BASIC").ShouldBe(1);
    }

    [Fact]
    public void Loss_of_pay_is_taken_from_the_part_of_the_month_it_falls_in()
    {
        // Two days absent before the revision: 13 payable days on the old structure, 15 on the new. Basic 20,000 × 13/30 =
        // ₹8,666.67 + ₹15,000 = ₹23,666.67; house rent 8,000 × 13/30 = ₹3,466.67 + ₹6,000 = ₹9,466.67.
        var result = April([new StructurePart(Structure(20_000), 13), new StructurePart(Structure(30_000), 15)]);

        Line(result, "BASIC").Amount.ShouldBe(23_666.67m);
        Line(result, "HRA").Amount.ShouldBe(9_466.67m);
        result.GrossEarnings.ShouldBe(33_133.34m);
    }

    [Fact]
    public void An_allowance_the_revision_dropped_is_paid_for_the_days_before_it()
    {
        // The old structure had a ₹3,000 special allowance, the new one none: ₹1,500 for the first 15 days.
        var special = new SalaryLineInput("SPECIAL", "Special Allowance", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, 3_000, 50);
        var result = April([new StructurePart(Structure(20_000, special), 15), new StructurePart(Structure(30_000), 15)]);

        (Line(result, "SPECIAL").Amount, Line(result, "SPECIAL").FullAmount).ShouldBe((1_500m, 3_000m));
        result.GrossEarnings.ShouldBe(36_500m);
        result.StandardGross.ShouldBe(42_000m);
    }

    [Fact]
    public void Pf_is_paid_on_the_wages_both_structures_earned()
    {
        // PF on actual wages: basic ₹25,000 is wages; house rent ₹10,000 is left out and under half of the ₹35,000, so PF wages are
        // ₹25,000 and the employee's 12 % is ₹3,000.
        var parts = new[] { new StructurePart(Structure(20_000), 15), new StructurePart(Structure(30_000), 15) };
        var result = PayrollCalculator.Calculate(new PayrollCalculationInput(2026, 4, 30, 30, parts[^1].Lines, [],
            new StatutoryProfile(true, true, false, null), 0, Parts: parts));

        (result.PfWage, result.EmployeePf).ShouldBe((25_000m, 3_000m));
    }

    [Fact]
    public void One_structure_in_the_month_is_paid_as_before()
    {
        var single = April([new StructurePart(Structure(20_000), 27)]);
        var plain = PayrollCalculator.Calculate(new PayrollCalculationInput(2026, 4, 30, 27, Structure(20_000), [], new StatutoryProfile(false, false, false, null), 0));

        single.Lines.Select(l => (l.Code, l.FullAmount, l.Amount)).ShouldBe(plain.Lines.Select(l => (l.Code, l.FullAmount, l.Amount)));
        (single.GrossEarnings, single.StandardGross).ShouldBe((18_000m + 7_200m, 28_000m));
    }
}
