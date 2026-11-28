namespace HyFib.HealthCare360.Platform.Files;

/// <summary>
/// Writes a stored document so that it is on the disk before the caller goes on. The document's row is committed
/// durably: PostgreSQL flushes its WAL to the disk at every commit. A document left in Windows' write cache when the power
/// goes would leave that row naming a file that is empty or torn, and the next backup would copy it as it is. So the
/// file is flushed to the disk (<c>FlushFileBuffers</c> on Windows, <c>fsync</c> elsewhere) before its row is saved.
/// </summary>
internal static class DurableFile
{
    private const int BufferSize = 1 << 16;

    /// <summary>
    /// Writes a new file and flushes it to the disk. Refuses to write over a file already there
    /// (<see cref="IOException"/>), so one document never takes another's place.
    /// </summary>
    public static async Task CreateAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
        await file.WriteAsync(content, cancellationToken);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Replaces a file's content in one step: the new content is written to <paramref name="temporaryPath"/> beside it
    /// and flushed to the disk, then renamed over it. After a power cut the file holds either its old content or the whole
    /// new content, never an empty or partly written file. A temporary file a cut-short replacement left is written over.
    /// The caller removes <paramref name="temporaryPath"/> if this throws.
    /// </summary>
    public static async Task ReplaceAsync(string path, ReadOnlyMemory<byte> content, string temporaryPath, CancellationToken cancellationToken)
    {
        await using (var file = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
        {
            await file.WriteAsync(content, cancellationToken);
            file.Flush(flushToDisk: true);
        }

        File.Move(temporaryPath, path, overwrite: true);
    }
}
