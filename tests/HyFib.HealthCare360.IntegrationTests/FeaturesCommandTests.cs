using HyFib.HealthCare360.Server;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The feature switch commands on the Server Node as the installer runs them (docs/modules/features.md, "Rollout
/// profiles"): <c>features check</c> reads a profile without the database, and every command refuses a profile it cannot
/// use with exit code 2 before it opens the database. Applying a profile to the database is proved by
/// <see cref="FeatureNeedsTests"/>, through the same service.
/// </summary>
public sealed class FeaturesCommandTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));

    public FeaturesCommandTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_profile_is_checked_before_the_database_is_opened()
    {
        var good = Write("good.json", """{ "site": "nana-theni", "wave": 1, "needsVersion": "1.0.0", "on": ["stores", "pharmacy"] }""");
        var broken = Write("broken.json", """{ "site": "nana-theni", "wave": 1, "needsVersion": "1.0.0", "on": ["pharmacy"] }""");
        var missing = Path.Combine(_folder, "missing.json");

        (await ServerCli.RunAsync(["features", "check", "--profile", good])).ShouldBe(0);
        (await ServerCli.RunAsync(["features", "check", "--profile", broken])).ShouldBe(2, "the pharmacy needs the stores");
        (await ServerCli.RunAsync(["features", "check", "--profile", missing])).ShouldBe(2);

        // A profile that cannot be used stops show and apply before they reach the database.
        (await ServerCli.RunAsync(["features", "show", "--profile", broken])).ShouldBe(2);
        (await ServerCli.RunAsync(["features", "apply", "--profile", broken])).ShouldBe(2);
        (await ServerCli.RunAsync(["features", "apply", "--profile", missing, "--dry-run"])).ShouldBe(2);

        // Without a profile, check and apply are not run at all: the usage is printed.
        (await ServerCli.RunAsync(["features", "apply"])).ShouldBe(2);
        (await ServerCli.RunAsync(["features", "check"])).ShouldBe(2);
    }

    private string Write(string name, string json)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, json);
        return path;
    }
}
