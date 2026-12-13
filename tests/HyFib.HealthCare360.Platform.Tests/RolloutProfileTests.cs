using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Rollout profiles (MODULE-ROLLOUT-PLAN.md, section 3.5): a small file naming the switches that are on, read and checked
/// before anything is changed. A profile that names a switch this version does not have, names one twice, turns one on
/// without what it needs, or needs a newer version is refused with every problem found. The release's own profiles
/// (deploy/rollout) are each one wave further than the one before.
/// </summary>
public sealed class RolloutProfileTests
{
    private static readonly Version Running = new(1, 1, 0);

    [Fact]
    public void A_profile_names_the_site_its_wave_the_version_it_needs_and_what_is_on()
    {
        var reading = RolloutProfile.Read("""
            {
              // Wave 1: the pharmacy and its stores.
              "site": "nana-theni",
              "wave": 1,
              "needsVersion": "1.1.0",
              "on": ["stores", "pharmacy"],
            }
            """, Running);

        reading.Problems.ShouldBeEmpty();
        var profile = reading.Profile.ShouldNotBeNull();
        profile.Site.ShouldBe("nana-theni");
        profile.Wave.ShouldBe(1);
        profile.NeedsVersion.ShouldBe(new Version(1, 1, 0));
        profile.On.ShouldBe(["stores", "pharmacy"]);
        profile.OnKeys.ShouldBe([FeatureKeys.Stores, FeatureKeys.Pharmacy], ignoreOrder: true);
    }

    [Fact]
    public void The_checksum_is_of_the_switches_whatever_their_order()
    {
        var one = Profile("""["stores", "pharmacy", "billing"]""");
        var other = Profile("""["billing", "pharmacy", "stores"]""");

        one.Checksum.ShouldBe(other.Checksum);
        one.Checksum.ShouldMatch("^[0-9a-f]{16}$");
        one.Checksum.ShouldBe(RolloutProfile.ChecksumOf(["pharmacy", "billing", "stores"]));
        Profile("""["stores"]""").Checksum.ShouldNotBe(one.Checksum);
        Profile("[]").Checksum.ShouldBe(RolloutProfile.ChecksumOf([]));
    }

    [Theory]
    [InlineData("""["features.stores"]""", "\"features.stores\": name the switch by its code, \"stores\".")]
    [InlineData("""["cafeteria"]""", "\"cafeteria\" is not a switch of this version of HC360 (features show lists them).")]
    [InlineData("""[42]""", "\"42\" is not a switch of this version of HC360 (features show lists them).")]
    [InlineData("""["stores", "stores"]""", "\"stores\" is listed twice.")]
    [InlineData("""["pharmacy"]""", "Pharmacy needs Stores and purchase. List it in \"on\" too (\"stores\").")]
    [InlineData("""["healthCheckups"]""", "Health check-ups needs Front office and Billing. List them in \"on\" too (\"frontOffice\", \"billing\").")]
    [InlineData("\"stores\"", "\"on\" must list the codes of the switches that are on (\"stores\", \"pharmacy\"); [] for none.")]
    public void A_profile_whose_switches_cannot_be_set_is_refused(string on, string problem)
    {
        var reading = RolloutProfile.Read(Json(on: on), Running);

        reading.Profile.ShouldBeNull();
        reading.Problems.ShouldBe([problem]);
    }

    [Theory]
    [InlineData("\"Nana Theni\"", "1", "\"1.1.0\"", "\"site\" must name the site")]
    [InlineData("null", "1", "\"1.1.0\"", "\"site\" must name the site")]
    [InlineData("\"nana-theni\"", "-1", "\"1.1.0\"", "\"wave\" must be the number of the wave, from 0.")]
    [InlineData("\"nana-theni\"", "\"1\"", "\"1.1.0\"", "\"wave\" must be the number of the wave, from 0.")]
    [InlineData("\"nana-theni\"", "1", "\"1.1\"", "\"needsVersion\" must be the oldest version")]
    [InlineData("\"nana-theni\"", "1", "\"1.1.0.0\"", "\"needsVersion\" must be the oldest version")]
    [InlineData("\"nana-theni\"", "1", "1.1", "\"needsVersion\" must be the oldest version")]
    public void A_profile_that_does_not_say_what_it_is_for_is_refused(string site, string wave, string needsVersion, string problem)
    {
        var reading = RolloutProfile.Read(Json(site, wave, needsVersion), Running);

        reading.Profile.ShouldBeNull();
        reading.Problems.ShouldHaveSingleItem().ShouldStartWith(problem);
    }

    [Fact]
    public void A_profile_for_a_newer_version_is_refused_until_the_upgrade()
    {
        var reading = RolloutProfile.Read(Json(needsVersion: "\"1.2.0\""), Running);

        reading.Profile.ShouldBeNull();
        reading.Problems.ShouldBe(["This profile needs HC360 1.2.0 or later, and this is 1.1.0: upgrade first (DEPLOYMENT.md, section 7)."]);

        RolloutProfile.Read(Json(needsVersion: "\"1.0.0\""), Running).Problems.ShouldBeEmpty();
        RolloutProfile.Read(Json(needsVersion: "\"1.1.0\""), Running).Problems.ShouldBeEmpty();
    }

    [Fact]
    public void Every_problem_is_given_not_only_the_first()
    {
        var reading = RolloutProfile.Read("""{ "site": "Nana", "wave": 1, "needsVersion": "9.0.0", "on": ["wards", "x"], "notes": "" }""", Running);

        reading.Profile.ShouldBeNull();
        reading.Problems.Count.ShouldBe(5);
        reading.Problems[0].ShouldBe("\"notes\" is not part of a rollout profile, which has \"site\", \"wave\", \"needsVersion\" and \"on\".");
        reading.Problems.ShouldContain(p => p.StartsWith("\"site\"", StringComparison.Ordinal));
        reading.Problems.ShouldContain(p => p.StartsWith("This profile needs HC360 9.0.0", StringComparison.Ordinal));
        reading.Problems.ShouldContain("\"x\" is not a switch of this version of HC360 (features show lists them).");
        reading.Problems.ShouldContain("Wards, beds and nursing needs Billing. List it in \"on\" too (\"billing\").");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    public void A_file_that_is_not_a_profile_is_refused(string json)
    {
        var reading = RolloutProfile.Read(json, Running);

        reading.Profile.ShouldBeNull();
        reading.Problems.ShouldHaveSingleItem().ShouldStartWith("The profile is not ");
    }

    [Fact]
    public void The_running_version_is_the_release_without_its_pre_release_label()
    {
        RolloutProfile.RunningVersion.ToString(3).ShouldBe(SystemHealthService.ProductVersion.Split('-')[0]);
    }

    [Fact]
    public async Task A_missing_file_is_named()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hc360-no-profile-{Guid.NewGuid():N}.json");

        var reading = await RolloutProfile.ReadFileAsync(path, TestContext.Current.CancellationToken);

        reading.Problems.ShouldBe([$"The profile {path} was not found."]);
    }

    [Fact]
    public void Each_release_profile_is_one_wave_further_and_the_last_turns_everything_on()
    {
        var folder = Path.Combine(ReleaseWorkflowTests.RepositoryRoot(), "deploy", "rollout");
        var sites = Directory.GetDirectories(folder);
        sites.ShouldNotBeEmpty();

        foreach (var site in sites)
        {
            var files = Directory.GetFiles(site, "*.json").Order(StringComparer.Ordinal).ToList();
            files.Count.ShouldBeGreaterThan(1, site);
            var waves = new List<RolloutProfile>();
            for (var wave = 0; wave < files.Count; wave++)
            {
                var path = Path.Combine(site, $"wave-{wave}.json");
                File.Exists(path).ShouldBeTrue($"{site} has {files.Count} profiles, so it has wave-0.json to wave-{files.Count - 1}.json.");
                var reading = RolloutProfile.Read(File.ReadAllText(path), RolloutProfile.RunningVersion);
                reading.Problems.ShouldBeEmpty(path);
                var profile = reading.Profile!;
                profile.Site.ShouldBe(Path.GetFileName(site), path);
                profile.Wave.ShouldBe(wave, path);
                waves.Add(profile);
            }

            waves[0].On.ShouldBeEmpty("A new database starts with every department off.");
            for (var i = 1; i < waves.Count; i++)
            {
                waves[i - 1].OnKeys.ShouldBeSubsetOf(waves[i].OnKeys, $"wave {i} keeps what wave {i - 1} turned on");
                waves[i].OnKeys.Count.ShouldBeGreaterThan(waves[i - 1].OnKeys.Count, $"wave {i} turns something on");
                (waves[i].NeedsVersion >= waves[i - 1].NeedsVersion).ShouldBeTrue($"wave {i} needs no older version than wave {i - 1}");
            }

            // A switch a release adds must be given a wave: the last profile, applied again, would turn it off otherwise.
            waves[^1].OnKeys.ShouldBe(FeatureCatalog.All.Select(f => f.Key), ignoreOrder: true);
        }
    }

    private static RolloutProfile Profile(string on) => RolloutProfile.Read(Json(on: on), Running).Profile.ShouldNotBeNull();

    private static string Json(string site = "\"nana-theni\"", string wave = "2", string needsVersion = "\"1.0.0\"", string on = "[]") =>
        $$"""{ "site": {{site}}, "wave": {{wave}}, "needsVersion": {{needsVersion}}, "on": {{on}} }""";
}
