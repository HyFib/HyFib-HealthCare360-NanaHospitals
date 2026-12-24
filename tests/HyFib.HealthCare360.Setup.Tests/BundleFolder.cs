using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace HyFib.HealthCare360.Setup.Tests;

/// <summary>
/// A hospital bundle in a temporary folder of its own, laid out as tools/release/New-HC360HospitalBundle.ps1 lays one out:
/// bundle.json, and on request the server package and the release's SHA256SUMS.txt. Removed when disposed.
/// </summary>
internal sealed class BundleFolder : IDisposable
{
    public const string GuidedInstallerText = "# The guided installer";

    public BundleFolder(bool signed = false, string version = "1.0.0", string runtime = "win-x64", int? build = null)
    {
        Path = Directory.CreateTempSubdirectory("hc360-setup-").FullName;
        Version = version;
        Runtime = runtime;
        File.WriteAllText(In("bundle.json"), JsonSerializer.Serialize(new
        {
            Product = "HyFib HealthCare360",
            Bundle = $"HC360-Hospital-{version}-{runtime}",
            Version = version,
            Runtime = runtime,
            Build = build,
            Signed = signed,
            Files = new[]
            {
                new { File = $"HC360-Server-{version}-{runtime}.zip" },
                new { File = $"HC360-Desktop-{version}-{runtime}.zip" },
                new { File = "prerequisites/postgresql-17.6-1-windows-x64.exe" },
            },
        }));
    }

    public string Path { get; }

    public string Version { get; }

    public string Runtime { get; }

    public string ServerZip => In($"HC360-Server-{Version}-{Runtime}.zip");

    public string In(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <summary>
    /// The server package, with these entries (by default the guided installer, the server and a document), and
    /// SHA256SUMS.txt, which lists it unless <paramref name="listed"/> is false.
    /// </summary>
    public void AddServerPackage(IEnumerable<(string Name, string Text)>? entries = null, bool listed = true)
    {
        using (var zip = ZipFile.Open(ServerZip, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in entries ?? [("deploy/Invoke-HC360Deployment.ps1", GuidedInstallerText),
                ("server/HyFib.HealthCare360.Server.exe", "MZ"), ("docs/deployment/DEPLOYMENT.md", "# Deployment")])
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(ServerZip)));
        var lines = listed ? $"{hash}  {System.IO.Path.GetFileName(ServerZip)}\n" : "";
        File.WriteAllText(In("SHA256SUMS.txt"), lines + $"{new string('0', 64)}  HC360-Desktop-{Version}-{Runtime}.zip\n");
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
