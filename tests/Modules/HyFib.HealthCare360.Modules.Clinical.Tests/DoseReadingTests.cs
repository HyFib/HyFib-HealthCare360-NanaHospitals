using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Seed;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A dose is read exactly or not at all (review medication-safety-1). The maximum-dose check and the quantity to dispense
/// work from <see cref="DoseCalculator.ParseDose"/>; a dose read as another number passes a check it should fail, or
/// dispenses the wrong quantity, where a dose not read at all is reported as not verified. "1,500 mg" was read as one
/// tablet, "1 000 mg" as one tablet and "15 mg/kg" as 15 mg.
/// </summary>
public sealed class DoseReadingTests
{
    private const int Most = 5000;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// The ways a whole number of milligrams (or tablets) is written in India: plain; grouped with commas, in thousands
    /// (1,500,000) or in lakhs (15,00,000); grouped with spaces, including the no-break and narrow no-break spaces word
    /// processors put in; in grams and in micrograms.
    /// </summary>
    public static TheoryData<string> WrittenForms =>
    [
        "mg", "mg with no space", "mg grouped with a comma", "mg grouped with a space", "mg grouped with a no-break space",
        "mg grouped with a narrow no-break space", "g", "gm", "mcg", "mcg grouped in thousands", "mcg grouped in lakhs",
        "mcg grouped with spaces", "\u00b5g with the micro sign", "\u03bcg with the Greek mu", "tab", "tablets grouped with a comma",
    ];

    [Theory]
    [MemberData(nameof(WrittenForms))]
    public void Every_whole_number_to_5000_is_read_exactly_in_each_written_form(string form)
    {
        var misread = new List<string>();
        for (var n = 1; n <= Most; n++)
        {
            var (text, expected) = Written(n, form);
            var read = DoseCalculator.ParseDose(text);
            if (read != expected)
            {
                misread.Add($"'{Visible(text)}' read as {Describe(read)}, not {Describe(expected)}");
            }
        }

        misread.ShouldBeEmpty($"{misread.Count} of {Most} misread, first: {string.Join("; ", misread.Take(5))}");
    }

    /// <summary>
    /// A separator where no group of thousands ends ("15,00 mg", "1 50 mg", or the decimal comma of "1,5 mg") could mean
    /// more than one number, so it is not read at all: never as the digits before it, nor as all the digits.
    /// </summary>
    [Theory]
    [InlineData(',')]
    [InlineData(' ')]
    public void A_number_grouped_where_no_thousands_end_is_not_read(char separator)
    {
        var read = new List<string>();
        for (var n = 10; n <= Most; n++)
        {
            var digits = n.ToString(Invariant);
            for (var at = 1; at < digits.Length; at++)
            {
                if (digits.Length - at == 3)
                {
                    continue; // "1,500" and "1 500": a group of thousands
                }

                var text = $"{digits[..at]}{separator}{digits[at..]} mg";
                if (DoseCalculator.ParseDose(text) is { } amount)
                {
                    read.Add($"'{text}' read as {Describe(amount)}");
                }
            }
        }

        read.ShouldBeEmpty($"{read.Count} read, first: {string.Join("; ", read.Take(5))}");
    }

    /// <summary>
    /// A unit the reader does not know is not read as a number of tablets, nor as a mass: "500 मिलीग्राम" (milligrams in
    /// Hindi) was read as 500 tablets. A dose in such a unit is reported as not verified.
    /// </summary>
    [Theory]
    [MemberData(nameof(DosesInUnknownUnits))]
    public void A_unit_the_reader_does_not_know_is_not_read_as_tablets_or_a_mass(string dose) =>
        DoseCalculator.ParseDose(dose)?.Unit.ShouldBe(AmountUnit.Other, $"'{dose}'");

    /// <summary>
    /// A strength is read in the unit it is written in, or not at all. A number with a unit the reader did not know was read
    /// as milligrams, so "100 μg" (micrograms with a Greek mu) was read as 100 mg and "5000 units" as 5000 mg; the dose
    /// check multiplies a number of tablets by the strength.
    /// </summary>
    [Theory]
    [MemberData(nameof(StrengthsInTheirUnits))]
    public void A_strength_is_read_in_the_unit_it_is_written_in(string strength) =>
        DoseCalculator.ParseStrengthMg(strength).ShouldBe(StrengthsRead[strength]);

    [Theory]
    [MemberData(nameof(StrengthsInUnknownUnits))]
    public void A_strength_in_a_unit_the_reader_does_not_know_is_not_read(string strength) =>
        DoseCalculator.ParseStrengthMg(strength).ShouldBeEmpty($"'{strength}'");

    /// <summary>
    /// A strength, a concentration or a frequency in digits other than 0 to 9 is not read. A frequency ("१-०-१") and a
    /// strength ("५०० mg") threw, as decimal.Parse cannot read those digits, so the check failed with the server's error
    /// instead of reporting the dose as not verified; and "1 ५०० mg" was read as 1 mg.
    /// </summary>
    [Fact]
    public void Digits_other_than_0_to_9_in_a_strength_or_a_frequency_are_not_read()
    {
        DoseCalculator.ParseCustomFrequency("\u0967-\u0966-\u0967").ShouldBeNull(); // १-०-१
        DoseCalculator.ParseStrengthMg("\u096b\u0966\u0966 mg").ShouldBeEmpty(); // ५०० mg
        DoseCalculator.ParseStrengthMg("1 \u096b\u0966\u0966 mg").ShouldBeEmpty(); // 1 ५०० mg
        DoseCalculator.ParseConcentrationMgPerMl("\u0968\u096b\u0966 mg/\u096b ml").ShouldBeEmpty(); // २५० mg/५ ml
    }

    /// <summary>A dose per kilogram is never read as a flat dose, whatever its number or spelling.</summary>
    [Theory]
    [InlineData("{0} mg/kg")]
    [InlineData("{0}mg/kg")]
    [InlineData("{0} mg / kg")]
    [InlineData("{0} mg per kg")]
    [InlineData("{0} mcg/kg")]
    [InlineData("{0} mg/kg/day")]
    [InlineData("{0:#,0} mg/kg")]
    public void A_dose_per_kilogram_is_never_read_as_a_flat_dose(string format)
    {
        var read = Enumerable.Range(1, Most)
            .Select(n => string.Format(Invariant, format, n))
            .Where(text => DoseCalculator.ParseDose(text) is not null)
            .ToList();

        read.ShouldBeEmpty($"{read.Count} read as flat doses, first: {string.Join("; ", read.Take(5))}");
    }

    /// <summary>
    /// A dose per kilogram is read as its number of mg per kg, in each way it is written, for the check to multiply by the
    /// patient's weight (<see cref="DoseCalculator.ParseDosePerKg"/>).
    /// </summary>
    [Theory]
    [InlineData("{0} mg/kg", "1")]
    [InlineData("{0}mg/kg", "1")]
    [InlineData("{0} mg / kg", "1")]
    [InlineData("{0} mg per kg", "1")]
    [InlineData("{0} MG/KG", "1")]
    [InlineData("{0:#,0} mg/kg", "1")]
    [InlineData("{0} mg/kg/dose", "1")]
    [InlineData("{0} mg/kg per dose", "1")]
    [InlineData("{0} mg/kg bd", "1")]
    [InlineData("{0} mcg/kg", "0.001")]
    [InlineData("{0} \u00b5g/kg", "0.001")]
    [InlineData("{0} g/kg", "1000")]
    public void Every_whole_number_to_5000_per_kilogram_is_read_in_mg_per_kg(string format, string mgPerUnit)
    {
        var misread = new List<string>();
        for (var n = 1; n <= Most; n++)
        {
            var text = string.Format(Invariant, format, n);
            var expected = new DoseAmount(n * decimal.Parse(mgPerUnit, Invariant), AmountUnit.Mg);
            var read = DoseCalculator.ParseDosePerKg(text);
            if (read != expected)
            {
                misread.Add($"'{text}' read as {Describe(read)}, not {Describe(expected)}");
            }
        }

        misread.ShouldBeEmpty($"{misread.Count} of {Most} misread, first: {string.Join("; ", misread.Take(5))}");
    }

    /// <summary>
    /// A daily total or a rate per kilogram is not a dose ("15 mg/kg/day" is given in parts the text does not say), and a
    /// dose by anything but a mass per kilogram is not one per kilogram: neither is read as a dose per kilogram.
    /// </summary>
    [Theory]
    [InlineData("{0} mg/kg/day")]
    [InlineData("{0} mg/kg per day")]
    [InlineData("{0} mg/kg/24 h")]
    [InlineData("{0} mg/kg/hr")]
    [InlineData("{0} mcg/kg/min")]
    [InlineData("{0} mg/kg x 2")]
    [InlineData("{0} mg/kg/doses")]
    [InlineData("{0} mg")]
    [InlineData("{0} tab")]
    [InlineData("{0} ml/kg")]
    [InlineData("{0} units/kg")]
    [InlineData("{0} mg/m2")]
    public void A_dose_that_is_not_one_per_kilogram_is_not_read_as_one(string format)
    {
        var read = Enumerable.Range(1, Most)
            .Select(n => string.Format(Invariant, format, n))
            .Where(text => DoseCalculator.ParseDosePerKg(text) is not null)
            .ToList();

        read.ShouldBeEmpty($"{read.Count} read per kilogram, first: {string.Join("; ", read.Take(5))}");
    }

    /// <summary>
    /// Text after the dose that changes its amount: another number, a fraction, a sum, a product or a rate; and a number in
    /// digits other than 0 to 9, which the reader cannot read.
    /// </summary>
    [Theory]
    [MemberData(nameof(DosesNotRead))]
    public void A_dose_the_text_goes_on_to_change_is_not_read(string dose) =>
        DoseCalculator.ParseDose(dose).ShouldBeNull($"'{dose}' was read as {Describe(DoseCalculator.ParseDose(dose))}");

    /// <summary>Words after the dose that leave its amount as it is: a frequency, a release form, an instruction.</summary>
    [Theory]
    [MemberData(nameof(DosesReadPastWords))]
    public void Words_that_leave_the_amount_as_it_is_are_read_past(string dose) =>
        DoseCalculator.ParseDose(dose).ShouldBe(ReadPast[dose]);

    public static TheoryData<string> DosesNotRead => [.. NotRead];

    public static TheoryData<string> DosesInUnknownUnits => [.. InUnknownUnits];

    public static TheoryData<string> DosesReadPastWords => [.. ReadPast.Keys];

    public static TheoryData<string> StrengthsInTheirUnits => [.. StrengthsRead.Keys];

    public static TheoryData<string> StrengthsInUnknownUnits => [.. StrengthsNotRead];

    /// <summary>Doses the text goes on to change, and doses per kilogram, which <see cref="DoseCalculator.ParseDose"/> does not read.</summary>
    private static readonly string[] NotRead =
    [
        "1 1/2 tab", "1-2 tab", "1 or 2 tabs", "1 to 2 tabs", "1 tab, 2 times a day", "500 mg x 2", "500 mg × 2", "1 + 1 tab",
        "1 and a half tab", "1 lakh IU", "2 thousand IU", "500 mg/day", "10 mg/m2", "5 mg per hour", "1, 500 mg", "1 ,500 mg",
        "1,5000 mg", ".5 mg", "५०० mg", "1 ५०० mg", "15 mg/kg", "15 mg/kg/day",
    ];

    /// <summary>Units the reader does not know: milligrams in Hindi (मिलीग्राम) and Tamil (மில்லிகிராம்), a pill in Hindi (गोली), microlitres.</summary>
    private static readonly string[] InUnknownUnits =
    [
        "500 \u092e\u093f\u0932\u0940\u0917\u094d\u0930\u093e\u092e", "500 \u0bae\u0bbf\u0bb2\u0bcd\u0bb2\u0bbf\u0b95\u0bbf\u0bb0\u0bbe\u0bae\u0bcd",
        "1 \u0917\u094b\u0932\u0940", "100 \u03bcl", "2 \u00e9tuis",
    ];

    private static readonly Dictionary<string, DoseAmount> ReadPast = new(StringComparer.Ordinal)
    {
        ["1 tab twice a day"] = new(1m, AmountUnit.Count),
        ["1 tab - twice a day"] = new(1m, AmountUnit.Count),
        ["1 tab after food"] = new(1m, AmountUnit.Count),
        ["500 mg SR"] = new(500m, AmountUnit.Mg),
        ["300 mg CR"] = new(300m, AmountUnit.Mg),
        ["1,500 mg stat"] = new(1500m, AmountUnit.Mg),
    };

    private static readonly Dictionary<string, decimal[]> StrengthsRead = new(StringComparer.Ordinal)
    {
        ["100 \u00b5g"] = [0.1m],
        ["100 \u03bcg"] = [0.1m],
        ["100 mcg"] = [0.1m],
        ["100 mcg/dose"] = [0.1m],
        ["1 g"] = [1000m],
        ["21.8 g"] = [21800m],
        ["500 mg"] = [500m],
        ["500"] = [500m],
        ["400 mg + 325 mg"] = [400m, 325m],
        ["400/325 mg"] = [400m, 325m],
        ["100 mg + 0.5 mg"] = [100m, 0.5m],
    };

    /// <summary>Strengths that are not masses, or not in a unit the reader knows, or in digits other than 0 to 9.</summary>
    private static readonly string[] StrengthsNotRead =
    [
        "5000 units", "40 U", "500 \u092e\u093f\u0932\u0940\u0917\u094d\u0930\u093e\u092e", "100 \u03bcl", "60000 IU", "1% w/w", "5% + 0.9%",
        "250 mg/5 ml", "40 IU/ml", "\u096b\u0966\u0966 mg", "1 \u096b\u0966\u0966 mg",
    ];

    /// <summary>Custom frequencies, read and not read, for the staff app's copy.</summary>
    private static readonly string[] Frequencies =
    [
        "1-0-1", "2-0-2", "1-1-1-1", "0-0-1", "1-0-1 after food", "8 hourly", "q6h", "every 12 hours", "alternate day", "every other day",
        "twice weekly", "thrice weekly", "once a week", "once daily", "twice a day", "as directed", "\u0967-\u0966-\u0967",
    ];

    /// <summary>
    /// Each dose the repository writes, in its tests, its journeys and its seed data, with how it is read: the doses
    /// doctors type, as this code base has met them. The seed data's doses must be among them.
    /// </summary>
    private static readonly Dictionary<string, DoseAmount?> AsWritten = new(StringComparer.Ordinal)
    {
        ["1 tab"] = new(1m, AmountUnit.Count),
        ["1 tablet"] = new(1m, AmountUnit.Count),
        ["2 tab"] = new(2m, AmountUnit.Count),
        ["2 tablets"] = new(2m, AmountUnit.Count),
        ["10 tab"] = new(10m, AmountUnit.Count),
        ["½ tab"] = new(0.5m, AmountUnit.Count),
        ["1/2 tab"] = new(0.5m, AmountUnit.Count),
        ["1"] = new(1m, AmountUnit.Count),
        ["1 cap"] = new(1m, AmountUnit.Count),
        ["1 capsule"] = new(1m, AmountUnit.Count),
        ["2 capsules"] = new(2m, AmountUnit.Count),
        ["1 sachet"] = new(1m, AmountUnit.Count),
        ["1 tab twice a day"] = new(1m, AmountUnit.Count),
        ["1 tab - twice a day"] = new(1m, AmountUnit.Count),
        ["0.25 mg"] = new(0.25m, AmountUnit.Mg),
        ["2 mg"] = new(2m, AmountUnit.Mg),
        ["4 mg"] = new(4m, AmountUnit.Mg),
        ["7.5 mg"] = new(7.5m, AmountUnit.Mg),
        ["15 mg"] = new(15m, AmountUnit.Mg),
        ["40 mg"] = new(40m, AmountUnit.Mg),
        ["120 mg"] = new(120m, AmountUnit.Mg),
        ["150 mg"] = new(150m, AmountUnit.Mg),
        ["500 mg"] = new(500m, AmountUnit.Mg),
        ["500mg"] = new(500m, AmountUnit.Mg),
        ["500 mg SR"] = new(500m, AmountUnit.Mg),
        ["300 mg CR"] = new(300m, AmountUnit.Mg),
        ["650 mg"] = new(650m, AmountUnit.Mg),
        ["1000 mg"] = new(1000m, AmountUnit.Mg),
        ["1500 mg"] = new(1500m, AmountUnit.Mg),
        ["1,500 mg"] = new(1500m, AmountUnit.Mg),
        ["1 000 mg"] = new(1000m, AmountUnit.Mg),
        ["0.5 g"] = new(500m, AmountUnit.Mg),
        ["1 g"] = new(1000m, AmountUnit.Mg),
        ["21.8 g"] = new(21800m, AmountUnit.Mg),
        ["100 mcg"] = new(0.1m, AmountUnit.Mg),
        ["250 mcg"] = new(0.25m, AmountUnit.Mg),
        ["0.5 ml"] = new(0.5m, AmountUnit.Ml),
        ["2 ml"] = new(2m, AmountUnit.Ml),
        ["5 ml"] = new(5m, AmountUnit.Ml),
        ["10 ml"] = new(10m, AmountUnit.Ml),
        ["500 ml"] = new(500m, AmountUnit.Ml),
        ["2000 ml"] = new(2000m, AmountUnit.Ml),
        ["2 puffs"] = new(2m, AmountUnit.Other),
        ["4 IU"] = new(4m, AmountUnit.Other),
        ["6 IU"] = new(6m, AmountUnit.Other),
        ["8 units"] = new(8m, AmountUnit.Other),
        ["5000 IU"] = new(5000m, AmountUnit.Other),
        ["60000 IU"] = new(60000m, AmountUnit.Other),
        ["1 vial"] = new(1m, AmountUnit.Other),
        ["1 ampoule"] = new(1m, AmountUnit.Other),
        ["15 mg/kg"] = null,
        ["100 mg/kg"] = null,
        ["As directed"] = null,
    };

    public static TheoryData<string> DosesAsWritten => [.. AsWritten.Keys];

    [Theory]
    [MemberData(nameof(DosesAsWritten))]
    public void Each_dose_the_repository_writes_is_read_as_it_means(string dose) =>
        DoseCalculator.ParseDose(dose).ShouldBe(AsWritten[dose], $"'{dose}'");

    [Fact]
    public void The_seed_datas_doses_are_read_as_they_mean() =>
        TemplateCatalogue.Templates.SelectMany(t => t.Medications).Select(m => m.Dose).Distinct()
            .Where(dose => !AsWritten.ContainsKey(dose))
            .ShouldBeEmpty("a seed dose is not in the table of doses as written: add it with how it must be read");

    /// <summary>
    /// The staff app reads doses, strengths and frequencies as the server does, to show the quantity the server will work out
    /// while the doctor types (src/web/apps/staff/src/modules/emr/dosing.ts). Its tests read the server's readings of the
    /// doses, strengths and frequencies here from <c>doseReadings.json</c>, kept beside them; this test fails when that file
    /// no longer says what the server reads. Write it again with HC360_WRITE_DOSE_FIXTURE=1.
    /// </summary>
    [Fact]
    public void The_staff_apps_copy_of_the_readings_matches_the_server()
    {
        const string writeVariable = "HC360_WRITE_DOSE_FIXTURE";
        var file = Path.Combine(RepositoryRoot(), "src", "web", "apps", "staff", "src", "test", "doseReadings.json");
        var current = DescribeReadings();
        if (Environment.GetEnvironmentVariable(writeVariable) == "1")
        {
            File.WriteAllText(file, current);
        }

        var committed = File.Exists(file) ? File.ReadAllText(file).ReplaceLineEndings("\n") : "";
        committed.ShouldBe(current,
            $"{Path.GetFileName(file)} no longer matches how the server reads doses. Run DoseReadingTests with {writeVariable}=1 to write it again, and commit it.");
    }

    /// <summary>The server's readings, by text, in ordinal order: a dose as its value and unit, a strength as mg per unit, a frequency as doses a day.</summary>
    private static string DescribeReadings()
    {
        static IEnumerable<string> Sorted(IEnumerable<string> texts) => texts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        static JsonNode? Number(decimal? value) =>
            value is { } v ? JsonValue.Create(decimal.Parse(v.ToString("G29", Invariant), Invariant)) : null;
        static JsonNode? Dose(DoseAmount? amount) =>
            amount is null ? null : new JsonObject { ["value"] = Number(amount.Value), ["unit"] = amount.Unit.ToString().ToLowerInvariant() };

        var json = new JsonObject
        {
            ["doses"] = new JsonObject(Sorted([.. AsWritten.Keys, .. NotRead, .. InUnknownUnits, .. ReadPast.Keys])
                .Select(d => KeyValuePair.Create(d, Dose(DoseCalculator.ParseDose(d))))),
            ["strengths"] = new JsonObject(Sorted([.. StrengthsRead.Keys, .. StrengthsNotRead])
                .Select(s => KeyValuePair.Create(s, (JsonNode?)new JsonArray([.. DoseCalculator.ParseStrengthMg(s).Select(mg => Number(mg))])))),
            ["frequencies"] = new JsonObject(Sorted(Frequencies)
                .Select(f => KeyValuePair.Create(f, Number(DoseCalculator.ParseCustomFrequency(f))))),
        };
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return json.ToJsonString(options).ReplaceLineEndings("\n") + "\n";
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

    private static (string Text, DoseAmount Expected) Written(int n, string form)
    {
        var mg = new DoseAmount(n, AmountUnit.Mg);
        var micrograms = n * 1000L;
        return form switch
        {
            "mg" => ($"{n} mg", mg),
            "mg with no space" => ($"{n}mg", mg),
            "mg grouped with a comma" => ($"{n.ToString("#,0", Invariant)} mg", mg),
            "mg grouped with a space" => ($"{Grouped(n, ' ')} mg", mg),
            "mg grouped with a no-break space" => ($"{Grouped(n, ' ')} mg", mg),
            "mg grouped with a narrow no-break space" => ($"{Grouped(n, ' ')} mg", mg),
            "g" => ($"{(n / 1000m).ToString(Invariant)} g", mg),
            "gm" => ($"{(n / 1000m).ToString(Invariant)} gm", mg),
            "mcg" => ($"{micrograms} mcg", mg),
            "mcg grouped in thousands" => ($"{micrograms.ToString("#,0", Invariant)} mcg", mg),
            "mcg grouped in lakhs" => ($"{InLakhs(micrograms)} mcg", mg),
            "mcg grouped with spaces" => ($"{Grouped(micrograms, ' ')} mcg", mg),
            "\u00b5g with the micro sign" => ($"{micrograms} \u00b5g", mg),
            "\u03bcg with the Greek mu" => ($"{micrograms} \u03bcg", mg),
            "tab" => ($"{n} tab", new DoseAmount(n, AmountUnit.Count)),
            "tablets grouped with a comma" => ($"{n.ToString("#,0", Invariant)} tablets", new DoseAmount(n, AmountUnit.Count)),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, null),
        };
    }

    /// <summary>In thousands, with <paramref name="separator"/> between the groups: 1 500 000.</summary>
    private static string Grouped(long value, char separator) =>
        value.ToString("#,0", Invariant).Replace(',', separator);

    /// <summary>In the Indian way: the last three digits, then pairs (15,00,000).</summary>
    private static string InLakhs(long value)
    {
        var digits = value.ToString(Invariant);
        if (digits.Length <= 3)
        {
            return digits;
        }

        var head = digits[..^3];
        var pairs = new StringBuilder();
        for (var i = head.Length; i > 0; i -= 2)
        {
            pairs.Insert(0, head[Math.Max(0, i - 2)..i]).Insert(0, i > 2 ? "," : string.Empty);
        }

        return $"{pairs},{digits[^3..]}";
    }

    private static string Describe(DoseAmount? amount) => amount is null ? "nothing" : $"{amount.Value.ToString(Invariant)} {amount.Unit}";

    private static string Visible(string text) => text.Replace(" ", "<nbsp>").Replace(" ", "<nnbsp>");
}
