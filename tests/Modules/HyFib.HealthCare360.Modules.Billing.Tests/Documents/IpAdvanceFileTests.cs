using System.Text;
using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests.Documents;

public class IpAdvanceFileTests
{
    [Fact]
    public void Every_advance_is_a_numbered_row_in_hospital_time_and_the_last_row_is_the_total()
    {
        var lines = Lines(Advance("NHRC260000001", 10_000m), Advance("NHRC260000002", 5_000m, reversed: 5_000m));

        lines[0].ShouldBe("No.,Advance no.,Date,Received by,Counter,UHID,IP no.,Patient,Age,Sex,Doctor,Ward,Mode,Amount,Not received");
        lines[1].ShouldBe("1,NHRC260000001,22-12-2026 10:15,Meena R,Reception,NH26000123,IP26000045,Ravi Kumar,42 y,Male,Dr Anand,General ward,Cash,10000.00,");
        lines[2].ShouldStartWith("2,NHRC260000002,");
        lines[2].ShouldEndWith(",5000.00,5000.00");
        lines[3].ShouldBe("Total,,,,,,,,,,,,,15000.00,5000.00");
        lines.Length.ShouldBe(4);
    }

    [Fact]
    public void A_cell_a_spreadsheet_would_run_as_a_formula_is_written_as_text()
    {
        Lines(Advance("NHRC260000001", 1m) with { PatientName = "=HYPERLINK(\"x\"),A" })[1].ShouldContain("\"'=HYPERLINK(\"\"x\"\"),A\"");
    }

    private static string[] Lines(params IpAdvanceListItem[] advances)
    {
        var file = IpAdvanceFile.Build(advances);
        file.AsSpan(0, 3).SequenceEqual(Encoding.UTF8.GetPreamble()).ShouldBeTrue("Excel reads Indian names with the byte order mark");
        return Encoding.UTF8.GetString(file, 3, file.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    private static IpAdvanceListItem Advance(string number, decimal amount, decimal reversed = 0m) => new(
        Guid.CreateVersion7(), number, new DateTimeOffset(2026, 12, 22, 4, 45, 0, TimeSpan.Zero), "Meena R", "Reception", Guid.CreateVersion7(), "NH26000123",
        "Ravi Kumar", "42 y", Gender.Male, Guid.CreateVersion7(), "IP26000045", "Dr Anand", "General ward", "Cash", amount, reversed);
}
