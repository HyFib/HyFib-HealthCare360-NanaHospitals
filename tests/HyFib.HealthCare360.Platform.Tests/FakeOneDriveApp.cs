using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.WindowsInterop;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The OneDrive app of a test: a folder of the test's own, which it looks after, and whose files it marks in sync, as Windows
/// would, once it uploads. A file written again after that is not in sync until it uploads again.
/// </summary>
internal sealed class FakeOneDriveApp : ISyncedFileStates, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _uploaded = new(StringComparer.OrdinalIgnoreCase);

    public FakeOneDriveApp() => Directory.CreateDirectory(Folder);

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"hc360-onedrive-{Guid.NewGuid():N}");

    /// <summary>OneDrive is signed in with this folder.</summary>
    public bool SignedIn { get; set; } = true;

    /// <summary>It uploads; false while it is paused, full or without internet.</summary>
    public bool Uploads { get; set; } = true;

    /// <summary>The documents' copies in the folder, by their path in it.</summary>
    public IReadOnlyList<string> Copies => Directory.Exists(Path.Combine(Folder, "files"))
        ? [.. Directory.EnumerateFiles(Path.Combine(Folder, "files"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'))]
        : [];

    /// <summary>It is signed in to another account: the folder is made anew, with nothing in it, and no file it uploaded before counts.</summary>
    public void SwitchAccount()
    {
        lock (_lock)
        {
            _uploaded.Clear();
            Directory.Delete(Folder, recursive: true);
            Directory.CreateDirectory(Folder);
        }
    }

    public bool IsLookedAfter(string folder) => SignedIn;

    public CloudFileState StateOf(string path)
    {
        if (!File.Exists(path))
        {
            return CloudFileState.NotThere;
        }

        lock (_lock)
        {
            var content = QuickXorHash.Of(File.ReadAllBytes(path));
            if (Uploads)
            {
                _uploaded[path] = content;
            }

            return _uploaded.TryGetValue(path, out var held) && held == content ? CloudFileState.InSync : CloudFileState.NotTakenUp;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }
}
