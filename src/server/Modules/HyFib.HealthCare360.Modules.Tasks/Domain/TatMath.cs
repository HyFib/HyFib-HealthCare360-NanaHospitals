namespace HyFib.HealthCare360.Modules.Tasks.Domain;

/// <summary>Turnaround statistics of finished tasks (TSK-06).</summary>
public static class TatMath
{
    /// <summary>The value at <paramref name="percentile"/> (0..1) of <paramref name="sorted"/> by linear interpolation; 0 for none.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        var rank = Math.Clamp(percentile, 0, 1) * (sorted.Count - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * (rank - lower));
    }

    public static TatStats Summarise(IEnumerable<double> minutes, int late)
    {
        var sorted = minutes.Order().ToList();
        return sorted.Count == 0
            ? new TatStats(0, 0, 0, 0, 0)
            : new TatStats(sorted.Count, Math.Round(sorted.Average(), 1), Math.Round(Percentile(sorted, 0.5), 1), Math.Round(Percentile(sorted, 0.9), 1), late);
    }
}

public sealed record TatStats(int Count, double AverageMinutes, double MedianMinutes, double P90Minutes, int Late);
