using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using static HyFib.HealthCare360.Tests.Shared.FilledCampFormat;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>The Excel format of a camp's visitors: the empty file, and what is made of a filled one.</summary>
public sealed class CampVisitorFileTests
{
    private static readonly MedicalCamp Camp = CampOf("NHMC260001");
    private static readonly byte[] Format = CampVisitorFile.Format(Camp);

    private static MedicalCamp CampOf(string number) =>
        MedicalCamp.Plan(number, "Free eye camp", new DateOnly(2026, 12, 21), "Andipatti panchayat hall", null, null, Guid.NewGuid(), null, null);

    private static IReadOnlyList<CampFileRow> Read(params object?[][] rows) => CampVisitorFile.Read(Fill(Format, rows), Camp).Value;

    private static string Refusal(byte[] content, MedicalCamp? camp = null)
    {
        var read = CampVisitorFile.Read(content, camp ?? Camp);
        read.IsFailure.ShouldBeTrue();
        return read.Error!.Fields!["file"].ShouldHaveSingleItem();
    }

    [Fact]
    public void Every_part_of_the_empty_file_is_well_formed_and_it_names_its_camp()
    {
        using var zip = new ZipArchive(new MemoryStream(Format));

        zip.Entries.Count.ShouldBe(7);
        foreach (var entry in zip.Entries)
        {
            using var part = entry.Open();
            Should.NotThrow(() => XDocument.Load(part), entry.FullName);
        }

        using var help = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open(), Encoding.UTF8);
        help.ReadToEnd().ShouldContain("NHMC260001");
    }

    [Fact]
    public void A_filled_row_becomes_the_person_the_entry_screen_would_send()
    {
        var row = Read(Row("Selvi M.", 38, "98000 02290", alternate: "98000 06620", aadhaar: "2345 6789 0124", agreed: "Yes", temperature: 98.6, pulse: 76, breathing: 16,
            pressure: "118/76", spO2: 98, height: 158, weight: 61.5, glucose: 104, timing: "After food")).ShouldHaveSingleItem();

        row.Number.ShouldBe(2);
        row.Problems.ShouldBeEmpty();
        row.Person.ShouldBe(new SaveCampVisitorRequest("Selvi M.", 38, null, "98000 02290", false, 98.6m, TemperatureUnit.Fahrenheit, 76, 16, 118, 76, 98, 158m, 61.5m, 104m,
            GlucoseTiming.PostPrandial, "98000 06620", "2345 6789 0124", MayContact: true, AadhaarConsent: true));
    }

    [Fact]
    public void Numbers_pasted_as_numbers_are_read_whole()
    {
        var person = Read(Row("Selvi M.", 38, 9800002290, aadhaar: 234567890124, agreed: "yes", weight: 61.499999999999993)).Single().Person;

        (person.Phone, person.AadhaarNumber, person.WeightKg).ShouldBe(("9800002290", "234567890124", 61.5m));
    }

    [Theory]
    [InlineData("None")]
    [InlineData("none")]
    [InlineData("No phone")]
    public void A_person_without_a_phone_says_so(string phone)
    {
        var row = Read(Row("Valli R.", 70, phone, "No")).Single();

        row.Problems.ShouldBeEmpty();
        (row.Person.NoPhone, row.Person.Phone, row.Person.MayContact).ShouldBe((true, null, false));
    }

    [Fact]
    public void Each_cell_that_cannot_be_read_is_named_by_its_row_and_column()
    {
        var rows = Read(
            Row("Selvi M.", "38 years", null, call: null, pulse: "76.5", pressure: "118", timing: "Morning"),
            Row(null, null, null, call: null),
            Row("Murugan K.", 42, "98000 02291", call: "Maybe"));

        rows.SelectMany(r => r.Problems).Select(p => (p.Row, p.Column)).ShouldBe(
            [
                (2, CampVisitorFile.PhoneColumn), (2, CampVisitorFile.AgeColumn), (2, CampVisitorFile.PulseColumn), (2, CampVisitorFile.PressureColumn),
                (2, CampVisitorFile.TimingColumn), (2, CampVisitorFile.ContactColumn), (4, CampVisitorFile.ContactColumn),
            ], ignoreOrder: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("No")]
    [InlineData("Later")]
    public void An_Aadhaar_number_without_a_yes_beside_it_is_a_cell_to_correct(string? agreed)
    {
        var problem = Read(Row("Selvi M.", 38, "98000 02290", aadhaar: "2345 6789 0124", agreed: agreed)).Single().Problems.ShouldHaveSingleItem();

        (problem.Row, problem.Column).ShouldBe((2, CampVisitorFile.AgreedColumn));
        problem.Message.ShouldContain("take the number out");
    }

    [Fact]
    public void Without_an_Aadhaar_number_nothing_need_be_written_beside_it()
    {
        Read(Row("Selvi M.", 38, "98000 02290"), Row("Valli R.", 21, "98000 02291", agreed: "No")).SelectMany(r => r.Problems).ShouldBeEmpty();
    }

    [Fact]
    public void Headings_may_lose_their_hint_or_their_star()
    {
        var tidied = Rename(Rename(Format, "Name *", "NAME"), "May we call later (Yes or No) *", "may we call later");

        CampVisitorFile.Read(Fill(tidied, Row("Selvi M.", 38, "98000 02290")), Camp).Value.Single().Person.MayContact.ShouldBeTrue();
    }

    [Fact]
    public void A_file_that_is_not_this_camps_filled_format_is_refused_with_what_to_do()
    {
        Refusal(Encoding.UTF8.GetBytes("Name,Age\nSelvi,38")).ShouldStartWith("This is not an Excel file.");
        Refusal([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]).ShouldContain("(.xls)");
        Refusal([(byte)'P', (byte)'K', 3, 4, 0, 0]).ShouldStartWith("The file could not be read.");
        Refusal([]).ShouldStartWith("This is not an Excel file.");
        Refusal(Format).ShouldStartWith("The file has nobody in it.");
        Refusal(Rename(Format, "May we call later (Yes or No) *", "Remarks")).ShouldContain(CampVisitorFile.ContactColumn);
        Refusal(Rename(Format, "Name *", "Village")).ShouldStartWith("This is not the camp visitors format.");
        Refusal(Fill(Format, Row("Selvi M.", 38, "98000 02290")), CampOf("NHMC260002")).ShouldContain("NHMC260001, not NHMC260002");
    }

    [Fact]
    public void As_many_people_as_the_file_allows_are_read_and_one_more_is_refused()
    {
        var most = Enumerable.Range(0, CampVisitorFile.MaxPeople).Select(i => Row($"Person {i}", 30, "None")).ToArray();

        Read(most).Count.ShouldBe(CampVisitorFile.MaxPeople);
        Refusal(Fill(Format, [.. most, Row("One more", 30, "None")])).ShouldContain("2,000");
    }
}
