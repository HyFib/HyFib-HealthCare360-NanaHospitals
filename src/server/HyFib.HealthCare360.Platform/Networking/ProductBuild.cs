using System.Globalization;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Platform.Networking;

/// <summary>
/// Which HC360 this is: the version, and for a build of the Release workflow its number, which tells two builds of one
/// version apart (Directory.Build.props, <c>HC360BuildNumber</c>), and the commit it was made from. The number and the
/// commit are build metadata: versions are compared without them.
/// </summary>
public sealed partial record ProductBuild(string Version, int? Build, string? Commit)
{
    /// <summary>
    /// Reads an assembly's informational version: <c>1.0.0+build.83.&lt;commit&gt;</c> from the Release workflow,
    /// <c>1.0.0+&lt;commit&gt;</c> from a developer's build, and <c>1.0.0</c> from one made outside the repository.
    /// </summary>
    public static ProductBuild Parse(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return new ProductBuild("1.0.0", null, null);
        }

        var parts = informationalVersion.Trim().Split('+', 2);
        if (parts.Length < 2 || MetadataPattern().Match(parts[1]) is not { Success: true } metadata)
        {
            return new ProductBuild(parts[0], null, null);
        }

        int? build = int.TryParse(metadata.Groups["build"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        return new ProductBuild(parts[0], build, metadata.Groups["commit"] is { Success: true } commit ? commit.Value : null);
    }

    [GeneratedRegex(@"^(?:build\.(?<build>\d+))?(?:(?:^|\.)(?<commit>[0-9a-f]{7,64}))?$")]
    private static partial Regex MetadataPattern();
}
