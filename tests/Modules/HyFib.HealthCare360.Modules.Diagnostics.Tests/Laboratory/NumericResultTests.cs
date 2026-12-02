using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// DX-5: how a numeric result is read, typed in or sent by an analyser. A comma groups digits only the Indian way
/// (1,23,456.7) or the Western way (123,456.7); a decimal comma ("0,3", "3,5") is not a number, so it is never stored as 3
/// or 35, flagged against the interval, and verified in bulk or automatically as a normal value. The cases are the staff
/// app's too (src/web/apps/staff/src/modules/lab/numericResults.json, read by flags.test.ts), so the screen previews what
/// the server stores.
/// </summary>
public sealed class NumericResultTests
{
    private static readonly ReferenceRange Potassium = Range(3.5m, 5.1m, 2.5m, 6.5m);

    public static TheoryData<string, string?, decimal> Read()
    {
        var data = new TheoryData<string, string?, decimal>();
        foreach (var item in Cases().GetProperty("read").EnumerateArray())
        {
            data.Add(item.GetProperty("text").GetString()!, item.GetProperty("comparator").GetString(), item.GetProperty("value").GetDecimal());
        }

        return data;
    }

    public static TheoryData<string> Refused()
    {
        var data = new TheoryData<string>();
        foreach (var item in Cases().GetProperty("refused").EnumerateArray())
        {
            data.Add(item.GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Read))]
    public void A_number_written_either_way_is_read_as_it_is_meant(string text, string? comparator, decimal value)
    {
        ResultInterpreter.TryParseNumeric(text, out var readComparator, out var read).ShouldBeTrue(text);

        (readComparator, read).ShouldBe((comparator, value), text);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Text_that_groups_no_digits_either_way_is_not_a_number(string text) =>
        ResultInterpreter.TryParseNumeric(text, out _, out _).ShouldBeFalse(text);

    /// <summary>
    /// A potassium of "3,5" (three and a half, written with a decimal comma) was read as 35 and flagged critically high;
    /// "0,3" of a test in range up to 5 was read as 3, a normal value. Both are asked for again, saying how to write them.
    /// </summary>
    [Theory]
    [InlineData("3,5")]
    [InlineData("0,3")]
    [InlineData("4,8")]
    public void A_decimal_comma_is_refused_with_how_to_write_the_number(string value)
    {
        var interpreted = ResultInterpreter.Interpret(Numeric(), Potassium, value);

        interpreted.IsFailure.ShouldBeTrue();
        interpreted.Error!.Message.ShouldBe(
            "Potassium needs a number: write decimals with a point (3.5, not 3,5), and commas only between groups of digits (1,20,000 or 120,000).");
    }

    [Fact]
    public void Another_text_that_is_not_a_number_is_refused_as_before() =>
        ResultInterpreter.Interpret(Numeric(), Potassium, "4 .5 mmol").Error!.Message.ShouldBe("Potassium needs a number (for example 12.5, <0.01 or >600).");

    [Fact]
    public void A_platelet_count_grouped_either_way_is_stored_as_the_same_number()
    {
        var platelets = Numeric(decimals: 0, name: "Platelet count", unit: "/µL");
        var range = Range(150_000m, 410_000m);

        ResultInterpreter.Interpret(platelets, range, "2,50,000").Value.ShouldBe(new InterpretedResult("250000", 250_000m, ResultFlag.Normal, "150000 - 410000"));
        ResultInterpreter.Interpret(platelets, range, "250,000").Value.ShouldBe(new InterpretedResult("250000", 250_000m, ResultFlag.Normal, "150000 - 410000"));
    }

    private static JsonElement Cases()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "web", "apps", "staff", "src", "modules", "lab", "numericResults.json")));
        return document.RootElement.Clone();
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HyFib.HealthCare360.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (HyFib.HealthCare360.slnx) was not found above the test's folder.");
    }
}
