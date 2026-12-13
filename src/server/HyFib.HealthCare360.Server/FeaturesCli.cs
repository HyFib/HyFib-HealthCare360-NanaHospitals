using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HyFib.HealthCare360.Server;

/// <summary>
/// The feature switches on the Server Node (MODULE-ROLLOUT-PLAN.md, section 3.5): <c>features show</c> says what is on,
/// <c>features check</c> reads a rollout profile without the database, and <c>features apply</c> sets every switch to
/// match one, keeping what each switch needs, and audits each change under the Windows account that ran it.
/// Exit codes: 0 done (or the hospital matches the profile), 1 refused (or it does not match), 2 the profile cannot be
/// used, 3 the database cannot be reached or is not up to date.
/// </summary>
internal static class FeaturesCli
{
    public const string Usage = """
          features show [--profile <file>]
              Lists the feature switches by section: each one on or off hospital-wide, and what it needs, then each branch
              that has turned a switch off for itself, and the checksum of the switches that are on. With --profile, says
              how the hospital differs from that rollout profile. Exit code 0 when it matches (or without --profile), 1
              when it does not.

          features check --profile <file>
              Checks a rollout profile against this version of HC360, without the database: every switch it names exists,
              each switch it turns on has what it needs, and this version is at least the one it needs. Exit code 0 when
              it can be applied, 2 when it cannot.

          features apply --profile <file> [--dry-run]
              Sets every switch hospital-wide to match the rollout profile: what it lists on, everything else off, in one
              change, each switch audited as on the Features screen under the Windows account that ran it. Refused, with
              nothing changed, when a switch would be on without what it needs, here or at a branch. --dry-run says what
              would change. The running servers take the change within seconds. Exit code 0 when done, 1 when refused, 2
              when the profile cannot be used, 3 when the database cannot be reached or is not up to date.
        """;

    public static async Task<int> CheckAsync(string path)
    {
        if (await ReadAsync(path) is not { } profile)
        {
            return 2;
        }

        Console.WriteLine($"{Path.GetFileName(path)} can be applied to HC360 {RolloutProfile.RunningVersion}: {Describe(profile)}.");
        return 0;
    }

    public static async Task<int> ShowAsync(string? path)
    {
        RolloutProfile? profile = null;
        if (path is not null && (profile = await ReadAsync(path)) is null)
        {
            return 2;
        }

        await using var app = CatalogueCli.BuildApplication();
        await using var scope = app.Services.CreateAsyncScope();
        if (await DatabaseProblemAsync(scope.ServiceProvider.GetRequiredService<HospitalDbContext>()) is { } problem)
        {
            await Console.Error.WriteLineAsync(problem);
            return 3;
        }

        var board = await scope.ServiceProvider.GetRequiredService<FeatureSwitches>().ReadAsync(CancellationToken.None);
        foreach (var line in Describe(board))
        {
            Console.WriteLine(line);
        }

        if (profile is null)
        {
            return 0;
        }

        Console.WriteLine();
        var (on, off) = Differences(board, profile);
        if (on.Count == 0 && off.Count == 0)
        {
            Console.WriteLine($"The hospital matches {Path.GetFileName(path)} ({Describe(profile)}).");
            return 0;
        }

        Console.WriteLine($"The hospital does not match {Path.GetFileName(path)} ({Describe(profile)}). To match it:");
        foreach (var line in Changes(on, off, "turn on", "turn off"))
        {
            Console.WriteLine(line);
        }

        return 1;
    }

    public static async Task<int> ApplyAsync(string path, bool dryRun)
    {
        if (await ReadAsync(path) is not { } profile)
        {
            return 2;
        }

        await using var app = CatalogueCli.BuildApplication();
        await using var scope = app.Services.CreateAsyncScope();
        if (await DatabaseProblemAsync(scope.ServiceProvider.GetRequiredService<HospitalDbContext>()) is { } problem)
        {
            await Console.Error.WriteLineAsync(problem);
            return 3;
        }

        var switches = scope.ServiceProvider.GetRequiredService<FeatureSwitches>();
        var account = $"{Environment.UserDomainName}\\{Environment.UserName}";
        var result = await switches.ApplyAsync(profile, dryRun, $"Server console ({account})", CancellationToken.None);
        if (result.IsFailure)
        {
            await Console.Error.WriteLineAsync($"Refused, and nothing was changed: {Path.GetFileName(path)} ({Describe(profile)}) cannot be applied.");
            await Console.Error.WriteLineAsync(result.Error!.Message);
            return 1;
        }

        var changes = result.Value;
        if (changes.TurnedOn.Count == 0 && changes.TurnedOff.Count == 0)
        {
            Console.WriteLine($"The hospital matches {Path.GetFileName(path)} ({Describe(profile)}) already: nothing was changed.");
            return 0;
        }

        if (dryRun)
        {
            Console.WriteLine($"Checked {Path.GetFileName(path)} ({Describe(profile)}): nothing was changed. Applied, it would:");
            foreach (var line in Changes(changes.TurnedOn, changes.TurnedOff, "turn on", "turn off"))
            {
                Console.WriteLine(line);
            }

            return 0;
        }

        await switches.SignalServersAsync(changes.Keys, CancellationToken.None);
        Console.WriteLine($"Applied {Path.GetFileName(path)} ({Describe(profile)}):");
        foreach (var line in Changes(changes.TurnedOn, changes.TurnedOff, "turned on", "turned off"))
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"Each change is in the audit log (feature.changed). The running servers take it within seconds. Checksum: {changes.Checksum}");
        return 0;
    }

    /// <summary>The switches by section, with each branch's own, and the checksum, as <c>features show</c> prints them.</summary>
    internal static IEnumerable<string> Describe(FeatureBoard board)
    {
        var width = FeatureCatalog.All.Max(f => f.Code.Length);
        foreach (var section in FeatureSections.All)
        {
            yield return section.Name;
            foreach (var state in board.Switches.Where(s => s.Feature.Section == section))
            {
                var needs = state.Feature.Needs.Count == 0
                    ? string.Empty
                    : $" (needs {string.Join(", ", state.Feature.Needs.Select(key => FeatureCatalog.Get(key).Code))})";
                yield return $"  {(state.Enabled ? "on " : "off")}  {state.Feature.Code.PadRight(width)}  {state.Feature.Name}{needs}";
            }

            yield return string.Empty;
        }

        foreach (var branch in board.OffAtBranches.GroupBy(o => o.Branch))
        {
            yield return $"{branch.Key} has turned off for itself: {string.Join(", ", branch.Select(o => o.Feature.Code))}";
        }

        yield return $"{board.On.Count} of {board.Switches.Count} switches are on hospital-wide. Checksum: {board.Checksum}";
    }

    /// <summary>What applying <paramref name="profile"/> would turn on and off, in the catalogue's order.</summary>
    internal static (IReadOnlyList<FeatureDefinition> On, IReadOnlyList<FeatureDefinition> Off) Differences(FeatureBoard board, RolloutProfile profile) =>
    (
        [.. board.Switches.Where(s => !s.Enabled && profile.OnKeys.Contains(s.Feature.Key)).Select(s => s.Feature)],
        [.. board.Switches.Where(s => s.Enabled && !profile.OnKeys.Contains(s.Feature.Key)).Select(s => s.Feature)]
    );

    private static IEnumerable<string> Changes(IReadOnlyList<FeatureDefinition> on, IReadOnlyList<FeatureDefinition> off, string onVerb, string offVerb)
    {
        if (on.Count > 0)
        {
            yield return $"  {onVerb}: {string.Join(", ", on.Select(f => f.Code))}";
        }

        if (off.Count > 0)
        {
            yield return $"  {offVerb}: {string.Join(", ", off.Select(f => f.Code))}";
        }
    }

    private static string Describe(RolloutProfile profile) =>
        $"{profile.Site}, wave {profile.Wave}, {profile.On.Count} {(profile.On.Count == 1 ? "switch" : "switches")} on, checksum {profile.Checksum}";

    private static async Task<RolloutProfile?> ReadAsync(string path)
    {
        var reading = await RolloutProfile.ReadFileAsync(path);
        if (reading.Profile is { } profile)
        {
            return profile;
        }

        await Console.Error.WriteLineAsync($"{path} cannot be used as a rollout profile:");
        foreach (var problem in reading.Problems)
        {
            await Console.Error.WriteLineAsync($"  {problem}");
        }

        return null;
    }

    private static async Task<string?> DatabaseProblemAsync(HospitalDbContext db)
    {
        try
        {
            return (await db.Database.GetPendingMigrationsAsync()).Any()
                ? "The database is not up to date with this version of HC360. Start the HC360 service once (it updates the database), then run the command again."
                : null;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return $"The HC360 database could not be reached: {ex.Message}";
        }
    }
}
