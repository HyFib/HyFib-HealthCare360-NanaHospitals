using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Features;

/// <summary>
/// The state of a rollout, as a small file kept in the repository and changed by pull request (MODULE-ROLLOUT-PLAN.md,
/// section 3.5): the switches that are on, hospital-wide. Whatever it does not list is off. It names switches only: no
/// secret and no personal data.
/// <code>{ "site": "nana-theni", "wave": 1, "needsVersion": "1.1.0", "on": ["stores", "pharmacy"] }</code>
/// </summary>
/// <param name="Site">The site it is for, in lower case with dashes (<c>nana-theni</c>).</param>
/// <param name="Wave">The wave it brings the site to (section 5).</param>
/// <param name="NeedsVersion">The oldest version of HC360 that knows every switch it names.</param>
/// <param name="On">The codes of the switches that are on, as the file lists them.</param>
public sealed partial record RolloutProfile(string Site, int Wave, Version NeedsVersion, IReadOnlyList<string> On)
{
    private static readonly string[] Properties = ["site", "wave", "needsVersion", "on"];

    /// <summary>The setting keys of the switches that are on.</summary>
    public IReadOnlySet<string> OnKeys { get; } = On.Select(code => FeatureKeys.Prefix + code).ToHashSet(StringComparer.Ordinal);

    /// <summary>The checksum of the switches it turns on, to compare with what <c>features show</c> prints.</summary>
    public string Checksum => ChecksumOf(On);

    /// <summary>This version of HC360, for <see cref="NeedsVersion"/>: 1.1.0 for a release candidate of 1.1.0 as well.</summary>
    public static Version RunningVersion { get; } =
        Version.TryParse(SystemHealthService.ProductVersion.Split('-')[0], out var version) ? version : new Version(1, 0, 0);

    /// <summary>
    /// The checksum of a set of switches that are on: the first 16 hexadecimal digits of the SHA-256 of their codes, in
    /// ordinal order, one to a line. The same set gives the same checksum whatever the order of the file.
    /// </summary>
    public static string ChecksumOf(IEnumerable<string> codes)
    {
        var text = string.Join('\n', codes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>
    /// Reads a profile and checks it against this version's switches: every switch it names exists, nothing is named
    /// twice, each switch it turns on has what it needs (<see cref="FeatureRules"/>), and this version is at least the one
    /// it needs. Every problem found is given, not only the first.
    /// </summary>
    public static RolloutProfileReading Read(string json, Version? running = null)
    {
        running ??= RunningVersion;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            return new RolloutProfileReading(null, [$"The profile is not valid JSON: {ex.Message}"]);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new RolloutProfileReading(null, ["The profile is not a JSON object."]);
            }

            var problems = new List<string>();
            foreach (var property in root.EnumerateObject().Where(p => !Properties.Contains(p.Name, StringComparer.Ordinal)))
            {
                problems.Add($"\"{property.Name}\" is not part of a rollout profile, which has \"site\", \"wave\", \"needsVersion\" and \"on\".");
            }

            var site = root.TryGetProperty("site", out var siteValue) && siteValue.ValueKind == JsonValueKind.String ? siteValue.GetString()! : null;
            if (site is null || !SiteName().IsMatch(site))
            {
                problems.Add("\"site\" must name the site in lower-case letters and digits, with dashes between words (\"nana-theni\").");
            }

            var wave = root.TryGetProperty("wave", out var waveValue) && waveValue.ValueKind == JsonValueKind.Number && waveValue.TryGetInt32(out var number)
                ? number
                : -1;
            if (wave is < 0 or > 99)
            {
                problems.Add("\"wave\" must be the number of the wave, from 0.");
            }

            Version? needsVersion = null;
            if (!root.TryGetProperty("needsVersion", out var versionValue) || versionValue.ValueKind != JsonValueKind.String
                || !Version.TryParse(versionValue.GetString(), out needsVersion) || needsVersion.Build < 0 || needsVersion.Revision >= 0)
            {
                problems.Add("\"needsVersion\" must be the oldest version of HC360 the profile works with, as MAJOR.MINOR.PATCH (\"1.1.0\").");
                needsVersion = null;
            }
            else if (needsVersion > running)
            {
                problems.Add($"This profile needs HC360 {needsVersion} or later, and this is {running}: upgrade first (DEPLOYMENT.md, section 7).");
            }

            var on = new List<string>();
            if (!root.TryGetProperty("on", out var onValue) || onValue.ValueKind != JsonValueKind.Array)
            {
                problems.Add("\"on\" must list the codes of the switches that are on (\"stores\", \"pharmacy\"); [] for none.");
            }
            else
            {
                foreach (var item in onValue.EnumerateArray())
                {
                    var code = item.ValueKind == JsonValueKind.String ? item.GetString()! : item.ToString();
                    if (item.ValueKind != JsonValueKind.String || FeatureCatalog.Find(FeatureKeys.Prefix + code) is null)
                    {
                        problems.Add(code.StartsWith(FeatureKeys.Prefix, StringComparison.Ordinal) && FeatureCatalog.Find(code) is not null
                            ? $"\"{code}\": name the switch by its code, \"{code[FeatureKeys.Prefix.Length..]}\"."
                            : $"\"{code}\" is not a switch of this version of HC360 (features show lists them).");
                    }
                    else if (on.Contains(code, StringComparer.Ordinal))
                    {
                        problems.Add($"\"{code}\" is listed twice.");
                    }
                    else
                    {
                        on.Add(code);
                    }
                }
            }

            var keys = on.Select(code => FeatureKeys.Prefix + code).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(FeatureRules.Problems(keys).Select(problem =>
                $"{problem.Message} List {(problem.Missing.Count == 1 ? "it" : "them")} in \"on\" too ({string.Join(", ", problem.Missing.Select(f => $"\"{f.Code}\""))})."));

            return problems.Count > 0 || site is null || needsVersion is null
                ? new RolloutProfileReading(null, problems)
                : new RolloutProfileReading(new RolloutProfile(site, wave, needsVersion, on), []);
        }
    }

    /// <summary>Reads the profile in a file, as <see cref="Read"/>.</summary>
    public static async Task<RolloutProfileReading> ReadFileAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
        {
            return new RolloutProfileReading(null, [$"The profile {path} was not found."]);
        }

        return Read(await File.ReadAllTextAsync(path, ct));
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SiteName();
}

/// <summary>A profile read from its file: the profile, or why it cannot be used.</summary>
public sealed record RolloutProfileReading(RolloutProfile? Profile, IReadOnlyList<string> Problems);
