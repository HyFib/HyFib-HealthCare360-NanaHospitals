using HyFib.HealthCare360.Platform.Files;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Writing a stored document so that it is on the disk before its row is committed. A power cut cannot be staged in a
/// test; what can be checked is that a document is written whole, never over another one, and that a replacement leaves
/// either the old content or the whole new content, never a mix and never an empty file.
/// </summary>
public sealed class DurableFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));

    public DurableFileTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Content(int length, byte seed) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 31 + seed))];

    [Fact]
    public async Task A_new_document_is_written_whole()
    {
        var path = Path.Combine(_root, "a.bin");
        var content = Content(300_000, 7);

        await DurableFile.CreateAsync(path, content, TestContext.Current.CancellationToken);

        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(content);
    }

    [Fact]
    public async Task A_new_document_never_writes_over_one_already_there()
    {
        var path = Path.Combine(_root, "a.bin");
        var earlier = Content(64, 1);
        await File.WriteAllBytesAsync(path, earlier, TestContext.Current.CancellationToken);

        await Should.ThrowAsync<IOException>(() => DurableFile.CreateAsync(path, Content(64, 2), TestContext.Current.CancellationToken));

        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(earlier);
    }

    [Fact]
    public async Task A_replaced_document_holds_the_new_content_and_nothing_is_left_beside_it()
    {
        var path = Path.Combine(_root, "a.bin");
        await File.WriteAllBytesAsync(path, Content(64, 1), TestContext.Current.CancellationToken);
        var replacement = Content(200_000, 9);

        await DurableFile.ReplaceAsync(path, replacement, path + ".rekey", TestContext.Current.CancellationToken);

        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(replacement);
        File.Exists(path + ".rekey").ShouldBeFalse();
    }

    [Fact]
    public async Task A_replacement_cut_short_leaves_the_old_content_in_place()
    {
        var path = Path.Combine(_root, "a.bin");
        var earlier = Content(64, 1);
        await File.WriteAllBytesAsync(path, earlier, TestContext.Current.CancellationToken);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => DurableFile.ReplaceAsync(path, Content(64, 2), path + ".rekey", stopped.Token));

        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(earlier);
    }

    [Fact]
    public async Task A_replacement_written_after_an_earlier_one_was_cut_short_still_goes_in()
    {
        // A power cut during an earlier rotation left its half-written file beside the document.
        var path = Path.Combine(_root, "a.bin");
        await File.WriteAllBytesAsync(path, Content(64, 1), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(path + ".rekey", Content(10, 3), TestContext.Current.CancellationToken);
        var replacement = Content(64, 4);

        await DurableFile.ReplaceAsync(path, replacement, path + ".rekey", TestContext.Current.CancellationToken);

        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).ShouldBe(replacement);
    }
}
