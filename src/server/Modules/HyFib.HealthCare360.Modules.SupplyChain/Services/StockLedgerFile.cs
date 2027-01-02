using System.Globalization;
using System.Text;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// The stock ledger as a file for Excel: CSV (UTF-8 with its byte-order mark), one line a movement and a totals line. A
/// name or remark that starts like a formula is kept as text.
/// </summary>
internal static class StockLedgerFile
{
    /// <param name="Quantity">Signed, in base units.</param>
    internal sealed record Line(
        DateTimeOffset OccurredAt,
        string? Store,
        string? ItemCode,
        string? ItemName,
        string? Unit,
        string BatchNumber,
        DateOnly? ExpiryDate,
        StockMovementType Movement,
        string? OtherStore,
        decimal Quantity,
        decimal BalanceAfter,
        decimal UnitCost,
        string? Document,
        string? By,
        string? Remarks);

    private static readonly string[] Headings =
    [
        "Date and time", "Store", "Item code", "Item", "Unit", "Batch", "Expiry", "Movement", "Other store", "In", "Out", "Balance", "Unit cost",
        "Value in", "Value out", "Document", "By", "Remarks",
    ];

    public static byte[] Build(IReadOnlyList<Line> lines)
    {
        var text = new StringBuilder();
        Append(text, Headings);
        foreach (var l in lines)
        {
            Append(text,
            [
                HospitalClock.ToLocalTime(l.OccurredAt).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture), Text(l.Store), Text(l.ItemCode), Text(l.ItemName),
                Text(l.Unit), Text(l.BatchNumber), l.ExpiryDate?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture), Name(l.Movement), Text(l.OtherStore),
                l.Quantity > 0 ? Quantity(l.Quantity) : null, l.Quantity < 0 ? Quantity(-l.Quantity) : null, Quantity(l.BalanceAfter), Cost(l.UnitCost),
                l.Quantity > 0 ? Amount(l.Quantity * l.UnitCost) : null, l.Quantity < 0 ? Amount(-l.Quantity * l.UnitCost) : null,
                Text(l.Document), Text(l.By), Text(l.Remarks),
            ]);
        }

        // Quantities of different items are in different units: they are added up only when the file is one item's.
        var oneItem = lines.Select(l => l.ItemCode).Distinct().Count() == 1;
        Append(text,
        [
            "Total", null, null, null, null, null, null, null, null,
            oneItem ? Quantity(lines.Sum(l => Math.Max(l.Quantity, 0m))) : null, oneItem ? Quantity(lines.Sum(l => Math.Max(-l.Quantity, 0m))) : null, null, null,
            Amount(lines.Sum(l => Math.Max(l.Quantity, 0m) * l.UnitCost)), Amount(lines.Sum(l => Math.Max(-l.Quantity, 0m) * l.UnitCost)), null, null, null,
        ]);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>The movement as the ledger's screen names it.</summary>
    internal static string Name(StockMovementType movement) => movement switch
    {
        StockMovementType.Grn => "Goods receipt",
        StockMovementType.Issue => "Issued",
        StockMovementType.TransferIn => "Transfer in",
        StockMovementType.TransferOut => "Transfer out",
        StockMovementType.Return => "Returned",
        StockMovementType.Adjustment => "Adjustment",
        StockMovementType.Sale => "Counter sale",
        StockMovementType.Dispense => "Dispensed",
        StockMovementType.Consumption => "Consumed",
        StockMovementType.ExpiryWriteOff => "Expiry write-off",
        StockMovementType.Opening => "Opening balance",
        StockMovementType.PurchaseReturn => "Returned to supplier",
        _ => movement.ToString(),
    };

    private static string Quantity(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Cost(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static void Append(StringBuilder text, IEnumerable<string?> cells) => text.AppendJoin(',', cells.Select(Quoted)).Append("\r\n");

    // Only a text can hold a formula; the file's own numbers and dates are written as they are.
    private static string? Text(string? value) => value is { Length: > 0 } && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    private static string Quoted(string? value) => value is null
        ? string.Empty
        : value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
}
