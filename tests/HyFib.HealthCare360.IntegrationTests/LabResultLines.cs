using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A verification names the version of each result its screen showed (L5): a line read from the sample's result sheet, or
/// returned by result entry, is sent as the pathologist's screen sends it. A line read before the result changed names a
/// version it no longer has, and is refused.
/// </summary>
internal static class LabResultLines
{
    /// <summary>The line as a result to verify: its id and the version it was shown at.</summary>
    public static VerifiedResult AsSeen(this ResultSheetLine line) => new(line.ResultId, line.Version);

    /// <summary>Each line as a result to verify.</summary>
    public static IReadOnlyList<VerifiedResult> AsSeen(this IEnumerable<ResultSheetLine> lines) => [.. lines.Select(line => line.AsSeen())];
}
