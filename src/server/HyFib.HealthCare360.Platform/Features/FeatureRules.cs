using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Features;

/// <summary>A switch that is on while one it needs is off.</summary>
/// <param name="Feature">The switch that is on.</param>
/// <param name="Missing">The switches it needs that are off, in the catalogue's order.</param>
public sealed record FeatureNeedProblem(FeatureDefinition Feature, IReadOnlyList<FeatureDefinition> Missing)
{
    /// <summary>"Wards, beds and nursing needs Billing."</summary>
    public string Message => $"{Feature.Name} needs {FeatureRules.Names(Missing)}.";
}

/// <summary>
/// What each switch needs (<see cref="FeatureDefinition.Needs"/>), and the refusals that keep a set of switches whole: a
/// switch is not turned on while something it needs is off, and a switch is not turned off while something that needs it
/// is on (MODULE-ROLLOUT-PLAN.md, section 3.2). Nothing is turned on or off on the administrator's behalf: the refusal
/// names what to change first.
/// </summary>
public static class FeatureRules
{
    /// <summary>The problem code of a switch turned on before what it needs.</summary>
    public const string NeedsCode = "feature.needs";

    /// <summary>The problem code of a switch turned off while something that needs it is on.</summary>
    public const string NeededCode = "feature.needed";

    /// <summary>The switches <paramref name="feature"/> needs.</summary>
    public static IReadOnlyList<FeatureDefinition> NeedsOf(FeatureDefinition feature) => [.. feature.Needs.Select(FeatureCatalog.Get)];

    /// <summary>The switches that need <paramref name="feature"/>, in the catalogue's order.</summary>
    public static IReadOnlyList<FeatureDefinition> NeededBy(FeatureDefinition feature) =>
        [.. FeatureCatalog.All.Where(f => f.Needs.Contains(feature.Key, StringComparer.Ordinal))];

    /// <summary>Every switch that is on in <paramref name="on"/> (keys) while one it needs is not, in the catalogue's order.</summary>
    public static IReadOnlyList<FeatureNeedProblem> Problems(IReadOnlySet<string> on) =>
    [
        .. FeatureCatalog.All
            .Where(f => on.Contains(f.Key))
            .Select(f => new FeatureNeedProblem(f, [.. NeedsOf(f).Where(need => !on.Contains(need.Key))]))
            .Where(p => p.Missing.Count > 0),
    ];

    /// <summary>
    /// Why <paramref name="feature"/> cannot be set to <paramref name="enabled"/> while the switches in <paramref name="on"/>
    /// (keys) are on; null when it can. <paramref name="where"/> names a branch, for a branch's own switch.
    /// </summary>
    public static Error? Refusal(FeatureDefinition feature, bool enabled, IReadOnlySet<string> on, string? where = null)
    {
        var at = where is null ? string.Empty : $" at {where}";
        if (enabled)
        {
            var missing = NeedsOf(feature).Where(need => !on.Contains(need.Key)).ToList();
            return missing.Count == 0
                ? null
                : Error.Rule(NeedsCode, $"{feature.Name} needs {Names(missing)}{at}: turn {Them(missing)} on first.") with
                {
                    Data = new { feature = feature.Code, needs = missing.Select(f => f.Code).ToList() },
                };
        }

        var needing = NeededBy(feature).Where(dependant => on.Contains(dependant.Key)).ToList();
        return needing.Count == 0
            ? null
            : Error.Rule(NeededCode, $"{feature.Name} cannot be turned off{at} while {Names(needing)} {(needing.Count == 1 ? "needs" : "need")} it: turn {Them(needing)} off first.") with
            {
                Data = new { feature = feature.Code, neededBy = needing.Select(f => f.Code).ToList() },
            };
    }

    /// <summary>
    /// "Billing", "Front office and Billing", "A, B and C"; names that hold a comma or an "and" of their own are kept apart
    /// with semicolons ("Doctor fees; Insurance and TPA; and Wards, beds and nursing").
    /// </summary>
    internal static string Names(IReadOnlyList<FeatureDefinition> features)
    {
        var names = features.Select(f => f.Name).ToList();
        if (names.Count < 2)
        {
            return names.Count == 0 ? string.Empty : names[0];
        }

        var apart = names.Any(n => n.Contains(',', StringComparison.Ordinal) || n.Contains(" and ", StringComparison.Ordinal));
        return apart
            ? string.Join("; ", names.Take(names.Count - 1)) + "; and " + names[^1]
            : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
    }

    private static string Them(IReadOnlyList<FeatureDefinition> features) => features.Count == 1 ? "it" : "them";
}
