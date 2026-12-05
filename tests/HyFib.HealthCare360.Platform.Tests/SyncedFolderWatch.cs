using System.Collections.Concurrent;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// What the OneDrive client would see of a synced folder, for the tests of the backups' synced-folder copy (SRS BKS-01):
/// every file and folder that appears in it, and every file that changes after it appeared. A file HC360 moves in whole
/// appears once and never changes; one written in place, or rewritten, changes after it appears, which the client would
/// upload half done or as a new version. <see cref="DrainAsync"/> waits until every change made so far has been seen.
/// </summary>
internal sealed class SyncedFolderWatch : IDisposable
{
    private readonly string _root;
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentQueue<(WatcherChangeTypes Change, string Path)> _seen = new();
    private readonly ConcurrentQueue<Exception> _errors = new();
    private volatile TaskCompletionSource? _marker;
    private volatile string? _markerPath;

    public SyncedFolderWatch(string root)
    {
        Directory.CreateDirectory(root);
        _root = root;
        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
            InternalBufferSize = 64 * 1024,
        };
        _watcher.Created += (_, e) => Seen(WatcherChangeTypes.Created, e.FullPath);
        _watcher.Changed += (_, e) => Seen(WatcherChangeTypes.Changed, e.FullPath);
        _watcher.Deleted += (_, e) => Seen(WatcherChangeTypes.Deleted, e.FullPath);
        _watcher.Renamed += (_, e) => Seen(WatcherChangeTypes.Renamed, e.FullPath);
        _watcher.Error += (_, e) => _errors.Enqueue(e.GetException());
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Every change seen so far, once a marker written now has been seen, the marker's own left out.</summary>
    public async Task<IReadOnlyList<(WatcherChangeTypes Change, string Path)>> DrainAsync(CancellationToken ct)
    {
        var marker = Path.Combine(_root, $"watch-marker-{Guid.NewGuid():N}");
        _marker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _markerPath = marker;
        await File.WriteAllBytesAsync(marker, [1], ct);
        await _marker.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        File.Delete(marker);
        _errors.ShouldBeEmpty("the watch lost changes, so it cannot tell what the OneDrive client would have seen");
        return [.. _seen.Where(e => !e.Path.StartsWith(marker, StringComparison.Ordinal))];
    }

    /// <summary>The files that changed after they appeared: what the OneDrive client would upload half done, or again.</summary>
    public static IReadOnlyList<string> RewrittenFiles(IEnumerable<(WatcherChangeTypes Change, string Path)> seen) =>
        [.. seen.Where(e => e.Change == WatcherChangeTypes.Changed && !Directory.Exists(e.Path) && Path.HasExtension(e.Path)).Select(e => e.Path).Distinct()];

    /// <summary>Files that appeared under a name of a file still being written, or of a lock.</summary>
    public static IReadOnlyList<string> WorkingFiles(IEnumerable<(WatcherChangeTypes Change, string Path)> seen) =>
        [.. seen.Select(e => e.Path).Where(IsWorkingFile).Distinct()];

    /// <summary>Whether a file's name is one of a file still being written (temporary, partial, staging) or of a lock.</summary>
    public static bool IsWorkingFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".staging", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".writing", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _watcher.Dispose();

    private void Seen(WatcherChangeTypes change, string path)
    {
        if (_markerPath is { } marker && string.Equals(path, marker, StringComparison.Ordinal))
        {
            _marker?.TrySetResult();
            return;
        }

        _seen.Enqueue((change, path));
    }
}
