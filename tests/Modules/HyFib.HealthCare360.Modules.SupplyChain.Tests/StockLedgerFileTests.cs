using System.Text;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

public sealed class StockLedgerFileTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 30, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void One_items_file_has_its_movements_in_hospital_time_and_its_total_quantities_and_values()
    {
        var lines = Read(
            Line("PCM500", StockMovementType.Grn, 100m, 100m) with { ExpiryDate = new DateOnly(2027, 11, 30) },
            Line("PCM500", StockMovementType.TransferOut, -30m, 70m) with { OtherStore = "OP Pharmacy" });

        lines.Length.ShouldBe(4);
        lines[1].ShouldBe("30-12-2026 10:00,Central store,PCM500,PCM500 tablet,TAB,B1,30-11-2027,Goods receipt,,100,,100,1.25,125.00,,GRN1,,");
        lines[2].ShouldBe("30-12-2026 10:00,Central store,PCM500,PCM500 tablet,TAB,B1,,Transfer out,OP Pharmacy,,30,70,1.25,,37.50,GRN1,,");
        lines[3].ShouldBe("Total,,,,,,,,,100,30,,,125.00,37.50,,,");
    }

    [Fact]
    public void Quantities_of_different_items_are_never_added_up()
    {
        var lines = Read(Line("PCM500", StockMovementType.Grn, 100m, 100m), Line("SYR10", StockMovementType.Grn, 4m, 4m));

        lines[^1].ShouldBe("Total,,,,,,,,,,,,,130.00,0.00,,,");
    }

    [Fact]
    public void A_text_that_starts_like_a_formula_stays_text_and_a_comma_stays_in_its_cell()
    {
        var lines = Read(Line("PCM500", StockMovementType.Adjustment, 1m, 1m) with { Remarks = "=1+1", Store = "Stores, ground floor" });

        lines[1].ShouldContain(",\"Stores, ground floor\",");
        lines[1].ShouldEndWith(",'=1+1");
    }

    private static StockLedgerFile.Line Line(string code, StockMovementType movement, decimal quantity, decimal balance) => new(
        At, "Central store", code, $"{code} tablet", "TAB", "B1", null, movement, null, quantity, balance, 1.25m, "GRN1", null, null);

    private static string[] Read(params StockLedgerFile.Line[] lines) =>
        Encoding.UTF8.GetString(StockLedgerFile.Build(lines)).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
}
