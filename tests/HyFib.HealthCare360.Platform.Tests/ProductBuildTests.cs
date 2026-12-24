using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The version HC360 shows: two builds of one version are told apart by the build number of the Release workflow, which
/// Directory.Build.props puts after a plus and the .NET SDK follows with the commit.
/// </summary>
public sealed class ProductBuildTests
{
    private const string Commit = "6e621244edf96996ebb6cd76b8b7b55c1e002732";

    [Theory]
    [InlineData("1.0.0+build.83." + Commit, "1.0.0", 83, Commit)]
    [InlineData("1.0.0+build.83", "1.0.0", 83, null)]
    [InlineData("1.0.0-rc.1+build.7." + Commit, "1.0.0-rc.1", 7, Commit)]
    [InlineData("1.0.0+" + Commit, "1.0.0", null, Commit)]
    [InlineData("1.0.0", "1.0.0", null, null)]
    [InlineData("1.0.0+something else", "1.0.0", null, null)]
    [InlineData("1.0.0+build.99999999999", "1.0.0", null, null)]
    [InlineData("", "1.0.0", null, null)]
    [InlineData(null, "1.0.0", null, null)]
    public void The_version_the_build_number_and_the_commit_are_read_apart(string? informational, string version, int? build, string? commit) =>
        ProductBuild.Parse(informational).ShouldBe(new ProductBuild(version, build, commit));

    [Fact]
    public void The_version_that_runs_carries_no_build_metadata()
    {
        SystemHealthService.ProductVersion.ShouldNotContain("+");
        SystemHealthService.Product.Version.ShouldBe(SystemHealthService.ProductVersion);
    }
}
