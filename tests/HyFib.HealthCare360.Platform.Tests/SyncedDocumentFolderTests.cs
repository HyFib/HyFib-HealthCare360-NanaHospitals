using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.WindowsInterop;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The documents' copies of a hospital without Microsoft 365: in a folder on the server that the OneDrive app uploads, each
/// counted as copied once Windows says that OneDrive holds it. The OneDrive app is a test's own (<see cref="FakeOneDriveApp"/>);
/// what Windows answers is asked of Windows itself where the tests run on it.
/// </summary>
public sealed class SyncedDocumentFolderTests
{
    private const string Document = "files/2027/01/0123456789abcdef0123456789abcdef.bin";
    private const long Gigabyte = 1024L * 1024 * 1024;
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_copy_is_written_whole_and_written_again_only_when_it_changed()
    {
        using var app = new FakeOneDriveApp();
        var folder = Folder(app);
        await folder.PutAsync(Document, new byte[] { 1, 2, 3 }, Ct);
        app.Copies.ShouldBe([Document], "the name it was written under is gone");
        folder.StateOf(Document).ShouldBe(CloudFileState.InSync);

        // The same content again: left as it is, so OneDrive has nothing to upload.
        app.Uploads = false;
        await folder.PutAsync(Document, new byte[] { 1, 2, 3 }, Ct);
        folder.StateOf(Document).ShouldBe(CloudFileState.InSync);

        // Re-encrypted: replaced, and not in OneDrive until it uploads again.
        await folder.PutAsync(Document, new byte[] { 4, 5, 6 }, Ct);
        (await File.ReadAllBytesAsync(folder.FullPath(Document), Ct)).ShouldBe([4, 5, 6]);
        folder.StateOf(Document).ShouldBe(CloudFileState.NotTakenUp);

        await folder.DeleteAsync(Document, Ct);
        app.Copies.ShouldBeEmpty();
        await folder.DeleteAsync(Document, Ct);
    }

    [Fact]
    public async Task A_folder_that_is_gone_or_that_no_onedrive_app_looks_after_takes_no_copy()
    {
        using var app = new FakeOneDriveApp();
        var folder = Folder(app);
        app.SignedIn = false;
        (await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync(Document, new byte[] { 1 }, Ct))).Failure.ShouldBe(OneDriveFailure.Credentials);
        app.Copies.ShouldBeEmpty("nothing is left where nobody uploads it");

        app.SignedIn = true;
        Directory.Delete(app.Folder, recursive: true);
        (await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync(Document, new byte[] { 1 }, Ct))).Failure.ShouldBe(OneDriveFailure.NotFound);
        Directory.Exists(app.Folder).ShouldBeFalse("a folder that went is not made again in its place");
    }

    [Fact]
    public async Task A_folder_keeps_its_id_and_one_made_anew_has_another()
    {
        using var app = new FakeOneDriveApp();
        var folder = Folder(app);
        var id = await folder.IdAsync(Ct);
        (await folder.IdAsync(Ct)).ShouldBe(id);

        Directory.Delete(app.Folder, recursive: true);
        Directory.CreateDirectory(app.Folder);
        (await folder.IdAsync(Ct)).ShouldNotBe(id);
    }

    [Fact]
    public async Task The_check_passes_once_onedrive_holds_its_file_and_says_what_to_look_at_when_it_does_not()
    {
        using var app = new FakeOneDriveApp();
        (await CheckAsync(app)).Code.ShouldBe(0);
        Directory.EnumerateFiles(app.Folder, "*", SearchOption.AllDirectories).ShouldBeEmpty("its file is deleted again");

        app.Uploads = false;
        var (code, error) = await CheckAsync(app);
        code.ShouldBe(2);
        error.ShouldContain("did not take the file up in time");
        error.ShouldContain("signed in, not paused, and have storage left");

        app.SignedIn = false;
        (code, error) = await CheckAsync(app);
        code.ShouldBe(2);
        error.ShouldContain("No OneDrive app on this server looks after");
    }

    [Fact]
    public void The_settings_take_a_folder_of_its_own_on_the_servers_disk()
    {
        using var app = new FakeOneDriveApp();
        var copy = new DocumentCopyOptions { SyncedFolder = app.Folder };
        (copy.Enabled, copy.IsSyncedFolder, copy.UsesGraph).ShouldBe((true, true, false));
        copy.Problems().ShouldBeEmpty();

        new DocumentCopyOptions { SyncedFolder = @"\\nas\documents" }.Problems().ShouldHaveSingleItem().ShouldContain("own disk");
        new DocumentCopyOptions { SyncedFolder = @"OneDrive\HC360" }.Problems().ShouldHaveSingleItem().ShouldContain("full path");
        new DocumentCopyOptions { SyncedFolder = app.Folder, ClientId = FakeGraph.ClientId }.Problems().ShouldHaveSingleItem().ShouldContain("not both");
        new DocumentCopyOptions { SyncedFolder = app.Folder, SyncedStorageGb = -1 }.Problems().ShouldHaveSingleItem().ShouldContain("SyncedStorageGb");

        // OneDrive uploads whatever is in the folder: HC360's keys and backups must not be.
        DocumentCopyOptions.SyncedFolderProblems(new PlatformOptions { DocumentCopy = copy }).ShouldBeEmpty();
        DocumentCopyOptions.SyncedFolderProblems(new PlatformOptions { DocumentCopy = copy, DataDirectory = Path.Combine(app.Folder, "data") })
            .ShouldContain(p => p.Contains("data directory", StringComparison.Ordinal));
    }

    [Fact]
    public void An_app_that_uploads_nothing_for_half_an_hour_is_critical_and_one_that_is_behind_a_warning()
    {
        var waiting = new SyncedCopyCounts(3, 0, 0, null);
        Warnings(SyncedCopyCounts.None, null, null, Start).ShouldBeEmpty();
        Warnings(waiting, null, Start, Start.AddMinutes(29)).ShouldBeEmpty("an upload takes a moment");

        var stopped = Warnings(waiting, null, Start, Start.AddMinutes(30)).ShouldHaveSingleItem();
        (stopped.Code, stopped.Severity).ShouldBe((DocumentCopyWarnings.NotUploadingCode, "critical"));
        stopped.Message.ShouldStartWith("3 document(s) are on this server alone");
        stopped.Message.ShouldContain("signed out, paused, full or without internet");

        var behind = Warnings(waiting with { Late = 2 }, null, Start.AddMinutes(25), Start.AddMinutes(30)).ShouldHaveSingleItem();
        (behind.Code, behind.Severity).ShouldBe((DocumentCopyWarnings.BacklogCode, "warning"));
        behind.Message.ShouldStartWith("2 document(s)");
    }

    [Theory]
    [InlineData(OneDriveFailure.NotFound, "see that the folder is there")]
    [InlineData(OneDriveFailure.Credentials, "OneDrive was signed out")]
    [InlineData(OneDriveFailure.Refused, "may not write there")]
    [InlineData(OneDriveFailure.Full, "disk the folder is on is full")]
    public void A_folder_hc360_cannot_use_for_ten_minutes_is_critical_and_says_what_to_do(OneDriveFailure failure, string advice)
    {
        var failing = new DocumentCopyHealth.Failing(Start, failure, "why");
        Warnings(SyncedCopyCounts.None, failing, null, Start.AddMinutes(9)).ShouldBeEmpty();
        var warning = Warnings(SyncedCopyCounts.None, failing, null, Start.AddMinutes(10)).ShouldHaveSingleItem();
        (warning.Code, warning.Severity).ShouldBe((DocumentCopyWarnings.FailingCode, "critical"));
        warning.Message.ShouldContain(advice);
    }

    [Fact]
    public void The_wait_for_an_upload_is_counted_from_the_last_one()
    {
        var clock = new Clock(Start);
        var health = new DocumentCopyHealth(clock);
        health.SawUploads(0, anyWait: true);
        health.NoUploadSince.ShouldBe(Start);
        clock.Now = Start.AddMinutes(10);
        health.SawUploads(0, anyWait: true);
        health.NoUploadSince.ShouldBe(Start);
        health.SawUploads(5, anyWait: true);
        health.NoUploadSince.ShouldBe(Start.AddMinutes(10));
        health.SawUploads(1, anyWait: false);
        health.NoUploadSince.ShouldBeNull();
    }

    [Fact]
    public void The_storage_is_said_to_fill_a_month_ahead_and_to_be_full()
    {
        SyncedFolderStorage.Warning(null, 5).ShouldBeNull("not added up yet");
        SyncedFolderStorage.Warning(new DocumentSizes(Gigabyte, 0), 5).ShouldBeNull();
        SyncedFolderStorage.Warning(new DocumentSizes(900 * Gigabyte, 0), 0).ShouldBeNull("nobody asked");

        // 3 GB left, 0.7 GB a week: 30 days.
        var soon = SyncedFolderStorage.Warning(new DocumentSizes(2 * Gigabyte, (long)(0.7 * Gigabyte)), 5).ShouldNotBeNull();
        (soon.Code, soon.Severity).ShouldBe((DocumentCopyWarnings.StorageLowCode, "warning"));
        soon.Message.ShouldContain("about 30 days");
        soon.Message.ShouldContain("-StorageGb");

        SyncedFolderStorage.Warning(new DocumentSizes(4 * Gigabyte, Gigabyte), 5).ShouldNotBeNull().Severity.ShouldBe("critical", "a week is left");
        SyncedFolderStorage.Warning(new DocumentSizes(6 * Gigabyte, Gigabyte), 5).ShouldNotBeNull().Message.ShouldContain("it is full");
        SyncedFolderStorage.Warning(new DocumentSizes(6 * Gigabyte, Gigabyte), 1024).ShouldBeNull("the account has more storage now");
    }

    [Fact]
    public void Windows_says_that_no_cloud_app_has_taken_up_an_ordinary_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            CloudFiles.StateOf(path).ShouldBe(CloudFileState.NotTakenUp);
            CloudFiles.IsLookedAfter(path).ShouldBeFalse();
        }
        finally
        {
            File.Delete(path);
        }

        CloudFiles.StateOf(path).ShouldBe(CloudFileState.NotThere);
        CloudFiles.StateOf(Path.Combine(path, "none", "none.bin")).ShouldBe(CloudFileState.NotThere);
    }

    private static IReadOnlyList<HealthWarning> Warnings(
        SyncedCopyCounts counts, DocumentCopyHealth.Failing? failing, DateTimeOffset? noUploadSince, DateTimeOffset now) =>
        DocumentCopyWarnings.SyncedWarnings(counts, failing, noUploadSince, @"C:\OneDrive\HC360 documents", now);

    private static SyncedDocumentFolder Folder(FakeOneDriveApp app) =>
        new(Options.Create(new PlatformOptions { DocumentCopy = new DocumentCopyOptions { SyncedFolder = app.Folder } }), app);

    private static async Task<(int Code, string Error)> CheckAsync(FakeOneDriveApp app)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();
        var code = await SyncedFolderCheckCommand.RunAsync(app.Folder, app, output, error, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(10), Ct);
        return (code, error.ToString());
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
