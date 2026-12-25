using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

/// <summary>A batch the counter could sell from now: in date, not held or recalled, with free stock.</summary>
public sealed record SellableBatch(Guid BatchId, string BatchNumber, DateOnly? ExpiryDate, decimal Available);

/// <summary>What one line of a sale at the counter takes of an item.</summary>
/// <param name="BatchId">The batch scanned or picked; null leaves it to first expiry, first out.</param>
/// <param name="CourseDays">The days the medicine will be taken: the prescription's, or those the pharmacist entered; null when not known.</param>
/// <param name="Reason">The pharmacist's reason for selling it short-dated.</param>
/// <param name="PaperShelfLifeDays">The shelf life a line entered from a paper sale is held to: its course, as it was before this rule.</param>
public sealed record CounterStockLine(Guid Key, decimal Quantity, Guid? BatchId, int? CourseDays, string? Reason, int PaperShelfLifeDays = 0);

/// <summary>
/// Short-dated stock at the counter (PH-01, PH-02), pure and unit-tested. A batch that expires within
/// <see cref="ShortDatedDays"/> days is not sold, on a prescription or to a walk-in customer. The one way round it is for a
/// medicine of which the store has nothing longer-dated: the pharmacist sells a batch that lasts the course, with a reason.
/// Issues to the wards and to camps keep rules of their own.
/// </summary>
public static class ShortDatedSales
{
    /// <summary>A batch expiring this many days from now, or sooner, is short-dated: the days within which stock is marked near expiry.</summary>
    public const int ShortDatedDays = 90;

    /// <summary>The longest course the pharmacist can enter, as for a prescription's line.</summary>
    public const int MaxCourseDays = 365;

    /// <summary>The refusal of a short-dated batch at the counter.</summary>
    public const string RefusalCode = "pharmacy.short_dated";

    /// <summary>The first expiry date that is not short-dated on <paramref name="day"/>.</summary>
    public static DateOnly LongerDatedFrom(DateOnly day) => day.AddDays(ShortDatedDays + 1);

    /// <summary>Whether a batch is short-dated on <paramref name="day"/>. One without an expiry date never is.</summary>
    public static bool IsShortDated(DateOnly? expiry, DateOnly day) => expiry < LongerDatedFrom(day);

    /// <summary>
    /// The days each line's batches must last, by line, for a sale made now of one item; or why it can't be sold as asked.
    /// <paramref name="batches"/> is what the store can sell of the item. A batch named that is not among them is left to the
    /// stock, which says what is wrong with it.
    /// </summary>
    public static Result<IReadOnlyDictionary<Guid, int>> Check(
        string itemName, IReadOnlyList<CounterStockLine> lines, IReadOnlyCollection<SellableBatch> batches, DateOnly today)
    {
        var shortDated = batches.Where(b => IsShortDated(b.ExpiryDate, today)).OrderBy(b => b.ExpiryDate).ToList();
        var longerDated = batches.Where(b => !IsShortDated(b.ExpiryDate, today)).OrderBy(b => b.ExpiryDate is null).ThenBy(b => b.ExpiryDate).ToList();
        SellableBatch? ShortNamed(CounterStockLine line) => shortDated.FirstOrDefault(b => b.BatchId == line.BatchId);

        if (longerDated.Count > 0 || shortDated.Count == 0)
        {
            if (lines.Select(ShortNamed).FirstOrDefault(b => b is not null) is { } named)
            {
                return Refused($"{itemName}: batch {named.BatchNumber} expires on {DocumentFormat.Date(named.ExpiryDate)}, within {ShortDatedDays} days. Sell batch {longerDated[0].BatchNumber} instead.");
            }

            var left = longerDated.Sum(b => b.Available);
            if (shortDated.Count > 0 && lines.Sum(l => l.Quantity) > left)
            {
                return Refused($"{itemName}: only {StockErrors.Format(left)} in stock expires after {ShortDatedDays} days. Sell that much: short-dated stock can be sold only when nothing longer-dated is left.");
            }

            return Days(lines, _ => ShortDatedDays + 1);
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Reason))
            {
                var held = string.Join(", ", shortDated.Select(b => $"batch {b.BatchNumber}, expiring {DocumentFormat.Date(b.ExpiryDate)}"));
                return Refused($"{itemName}: everything in stock expires within {ShortDatedDays} days ({held}). Give the reason to sell it short-dated.");
            }

            if (line.CourseDays is not > 0)
            {
                return Refused($"{itemName}: enter for how many days it will be taken, to check that the batch lasts.");
            }

            var lastTo = today.AddDays(line.CourseDays.Value);
            if (ShortNamed(line) is { } batch && batch.ExpiryDate < lastTo)
            {
                return Refused($"{itemName}: batch {batch.BatchNumber} expires on {DocumentFormat.Date(batch.ExpiryDate)}, before the {Course(line)} course ends on {DocumentFormat.Date(lastTo)}.");
            }

            var lasting = shortDated.Where(b => b.ExpiryDate >= lastTo).Sum(b => b.Available);
            if (line.BatchId is null && lasting < line.Quantity)
            {
                return Refused(lasting > 0
                    ? $"{itemName}: only {StockErrors.Format(lasting)} in stock lasts the {Course(line)} course, to {DocumentFormat.Date(lastTo)}."
                    : $"{itemName}: nothing in stock lasts the {Course(line)} course, to {DocumentFormat.Date(lastTo)}.");
            }
        }

        return Days(lines, l => l.CourseDays!.Value);
    }

    /// <summary>
    /// As <see cref="Check"/>, for a sale entered from paper after a downtime. The medicine has already been handed over, so
    /// it is not refused for what the store holds today: a batch short-dated on <paramref name="saleDay"/>, the day on the
    /// paper, needs only the reason. A line that names no batch takes longer-dated stock when that covers it.
    /// </summary>
    public static Result<IReadOnlyDictionary<Guid, int>> CheckFromPaper(
        string itemName, IReadOnlyList<CounterStockLine> lines, IReadOnlyCollection<SellableBatch> batches, DateOnly saleDay, DateOnly today)
    {
        var longerDated = batches.Where(b => !IsShortDated(b.ExpiryDate, saleDay)).ToList();
        var toLongerDated = Math.Max(LongerDatedFrom(saleDay).DayNumber - today.DayNumber, 0);
        var covered = longerDated.Sum(b => b.Available) >= lines.Sum(l => l.Quantity);
        var anyShort = batches.Count > longerDated.Count;
        var takesLonger = lines.Where(l => l.BatchId is null && (covered || !anyShort)).Select(l => l.Key).ToHashSet();
        foreach (var line in lines.Where(l => !takesLonger.Contains(l.Key) && string.IsNullOrWhiteSpace(l.Reason)))
        {
            var named = batches.FirstOrDefault(b => b.BatchId == line.BatchId);
            if (line.BatchId is null || (named is not null && IsShortDated(named.ExpiryDate, saleDay)))
            {
                var what = named is null ? "some of it" : $"batch {named.BatchNumber}, expiring {DocumentFormat.Date(named.ExpiryDate)},";
                return Refused($"{itemName}: {what} was within {ShortDatedDays} days of its expiry on {DocumentFormat.Date(saleDay)}. Give the reason it was sold short-dated.");
            }
        }

        return Days(lines, l => takesLonger.Contains(l.Key) ? Math.Max(toLongerDated, l.PaperShelfLifeDays) : l.PaperShelfLifeDays);
    }

    private static string Course(CounterStockLine line) => $"{line.CourseDays}-day";

    private static Error Refused(string message) => Error.Rule(RefusalCode, message);

    private static Result<IReadOnlyDictionary<Guid, int>> Days(IReadOnlyList<CounterStockLine> lines, Func<CounterStockLine, int> days) =>
        lines.ToDictionary(l => l.Key, days);
}
