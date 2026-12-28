using System.Net;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The document copy to a personal account's OneDrive, for a hospital without Microsoft 365: an administrator connects it
/// once with a code typed at Microsoft's own page; HC360 keeps the sign-in, renews it, reaches its own folder alone, and
/// says plainly when Microsoft no longer takes it; and every document is copied again when the account is another one.
/// Against <see cref="FakeGraph"/>.
/// </summary>
public sealed class PersonalOneDriveTests
{
    private const string Owner = "owner@example.com";
    private const string InAppFolder = FakeGraph.AppFolder + "/HC360/";
    private const long Megabyte = 1024 * 1024;
    private const long Gigabyte = 1024 * Megabyte;
    private static readonly Guid Admin = Guid.Parse("0193a000-0000-7000-8000-0000000000a1");

    private readonly FakeGraph _graph = new();
    private readonly MemoryStore _store = new();
    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 27, 6, 0, 0, TimeSpan.Zero));
    private readonly DocumentCopyHealth _health;
    private readonly PersonalOneDriveTokens _tokens;
    private readonly OneDriveFolder _folder;
    private readonly PersonalOneDriveConnection _connection;

    public PersonalOneDriveTests()
    {
        var options = FakeGraph.PersonalOptions();
        _health = new DocumentCopyHealth(_clock);
        _tokens = new PersonalOneDriveTokens(options, _graph.Clients(), _store, _clock, NullLogger<PersonalOneDriveTokens>.Instance);
        _folder = new OneDriveFolder(options, _tokens, _graph.Clients());
        _connection = Connection(options);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_administrator_connects_it_once_with_a_code_and_the_folder_is_checked()
    {
        (await _connection.StatusAsync(Admin, Ct)).State.ShouldBe(PersonalOneDriveStates.NotConnected);

        var started = (await _connection.StartAsync(Admin, "Asha", Ct)).Value;
        (started.State, started.UserCode, started.VerificationUri).ShouldBe((PersonalOneDriveStates.Connecting, FakeGraph.UserCode, "https://www.microsoft.com/link"));
        (await _connection.StatusAsync(Guid.NewGuid(), Ct)).UserCode.ShouldBeNull("the code is for the administrator who asked for it");

        _graph.CodeUsedBy = Owner;
        await _connection.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var status = await _connection.StatusAsync(Admin, Ct);
        (status.State, status.Account, status.ConnectedBy, status.Problem, status.UserCode).ShouldBe((PersonalOneDriveStates.Connected, Owner, "Asha", null, null));
        status.ReachedAt.ShouldNotBeNull("the folder took a test file");
        _graph.Files.ShouldBeEmpty("the test file is deleted");
        _graph.Requests.ShouldContain(r => r.Method == HttpMethod.Put && r.Uri.AbsolutePath.StartsWith("/v1.0/me/drive/special/approot:/HC360/check/", StringComparison.Ordinal));
        _store.CopiedAgain.ShouldBe(1, "nothing was copied to this OneDrive before");
        _store.Audited.Select(a => a.Action).ShouldBe(["documents.onedrive_connecting", "documents.onedrive_connected"]);
    }

    [Fact]
    public async Task Documents_are_put_in_hc360s_own_folder_read_back_listed_and_deleted()
    {
        await ConnectAsync();
        var bytes = "scan"u8.ToArray();

        var put = await _folder.PutAsync("files/2026/12/a.bin", bytes, Ct);

        put.ShouldBe(new OneDriveFile("files/2026/12/a.bin", 4, QuickXorHash.Of(bytes)));
        _graph.Files[InAppFolder + "files/2026/12/a.bin"].ShouldBe(bytes);
        (await _folder.ReadAsync("files/2026/12/a.bin", Ct)).ShouldBe(bytes);

        // Microsoft documents no delta for an app folder's permission: the folder is listed whole instead, its folders too.
        await _folder.PutAsync("files/2027/01/b.bin", bytes, Ct);
        _graph.Put("Private/photo.jpg", [1]);
        var changes = await _folder.ChangesAsync(null, Ct);
        changes.Files.Select(f => f.Path).ShouldBe(["files/2026/12/a.bin", "files/2027/01/b.bin"], "and nothing else of the account's");
        (await _folder.ChangesAsync(changes.Next, Ct)).Files.Count.ShouldBe(2);
        _graph.Requests.ShouldNotContain(r => r.Uri.AbsolutePath.Contains("/delta", StringComparison.Ordinal));

        (await _folder.DeleteAsync("files/2026/12/a.bin", Ct)).ShouldBeTrue();
        _graph.Files.Keys.ShouldNotContain(InAppFolder + "files/2026/12/a.bin");
    }

    [Fact]
    public async Task The_sign_in_is_renewed_by_itself_and_the_newest_saved_once_a_day()
    {
        await ConnectAsync();
        var first = _store.Account!.RefreshToken;

        _clock.Now += TimeSpan.FromHours(2);
        await _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct);
        _store.Account.RefreshToken.ShouldBe(first, "not a day old yet: Microsoft still takes it");

        _clock.Now += TimeSpan.FromHours(23);
        await _folder.PutAsync("files/2026/12/b.bin", new byte[] { 1 }, Ct);
        _store.Account.RefreshToken.ShouldNotBe(first);
        _store.Account.RenewedAt.ShouldBe(_clock.Now);
        _graph.RefreshTokens.ShouldContain(_store.Account.RefreshToken!);
    }

    [Fact]
    public async Task A_sign_in_microsoft_no_longer_takes_is_said_to_have_ended_until_it_is_made_again()
    {
        await ConnectAsync();
        _graph.RevokeTokens();
        _graph.RefreshTokens.Clear();

        var refused = await Should.ThrowAsync<OneDriveException>(() => _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));
        (refused.Failure, refused.Passes).ShouldBe((OneDriveFailure.Credentials, false));
        refused.Message.ShouldContain("invalid_grant: AADSTS70000");
        refused.Message.ShouldNotContain("Trace ID");

        var status = await _connection.StatusAsync(Admin, Ct);
        status.State.ShouldBe(PersonalOneDriveStates.Ended);
        status.Problem.ShouldNotBeNull().ShouldContain("no longer takes HC360's sign-in");

        // The next saves do not each wait for the same refusal.
        var asked = _graph.Requests.Count;
        await Should.ThrowAsync<OneDriveException>(() => _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));
        _graph.Requests.Count.ShouldBe(asked);

        _clock.Now += TimeSpan.FromMinutes(1);
        await ConnectAsync();
        (await _connection.StatusAsync(Admin, Ct)).State.ShouldBe(PersonalOneDriveStates.Connected);
        await _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct);
        _store.CopiedAgain.ShouldBe(1, "the same account and folder: the copies made are still there");
    }

    [Fact]
    public async Task Another_account_gets_every_document_again()
    {
        await ConnectAsync();
        _clock.Now += TimeSpan.FromMinutes(1);
        await ConnectAsync("another@example.com");

        _store.CopiedAgain.ShouldBe(2);
        (await _connection.StatusAsync(Admin, Ct)).Account.ShouldBe("another@example.com");
    }

    [Fact]
    public async Task The_hospitals_own_microsoft_365_in_its_place_gets_every_document_and_the_sign_in_is_forgotten()
    {
        await ConnectAsync();
        var organization = Connection(FakeGraph.Options());

        await organization.CopyAgainWhatIsElsewhereAsync(Ct);
        await organization.CopyAgainWhatIsElsewhereAsync(Ct);

        _store.CopiedAgain.ShouldBe(2, "once for connecting it, once for the hospital's own");
        var kept = _store.Account.ShouldNotBeNull();
        (kept.Connected, kept.Subject).ShouldBe((false, null));
        _store.Audited[^1].Action.ShouldBe("documents.onedrive_replaced");
    }

    [Fact]
    public async Task The_internet_down_is_no_end_of_the_connection()
    {
        await ConnectAsync();
        _clock.Now += TimeSpan.FromHours(2);
        _graph.Offline = true;

        (await Should.ThrowAsync<OneDriveException>(() => _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct))).Passes.ShouldBeTrue();
        (await _connection.StatusAsync(Admin, Ct)).State.ShouldBe(PersonalOneDriveStates.Connected);

        _graph.Offline = false;
        await _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct);
    }

    [Theory]
    [InlineData("authorization_declined", "declined")]
    [InlineData("expired_token", "ran out")]
    [InlineData("invalid_client", "refused the sign-in")]
    public async Task A_code_that_is_not_used_connects_nothing_and_says_why(string error, string says)
    {
        _graph.CodeError = error;

        (await _connection.StartAsync(Admin, "Asha", Ct)).IsSuccess.ShouldBeTrue();
        await _connection.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var status = await _connection.StatusAsync(Admin, Ct);
        status.State.ShouldBe(PersonalOneDriveStates.NotConnected);
        status.Problem.ShouldNotBeNull().ShouldContain(says);
        _store.Account.ShouldBeNull();
    }

    [Fact]
    public async Task A_sign_in_that_did_not_give_the_folder_connects_nothing()
    {
        _graph.GrantedScope = "openid profile email";

        await ConnectAsync();

        var status = await _connection.StatusAsync(Admin, Ct);
        status.State.ShouldBe(PersonalOneDriveStates.NotConnected);
        status.Problem.ShouldNotBeNull().ShouldContain("did not let HC360 keep files in its own folder");
    }

    [Fact]
    public async Task Disconnected_it_copies_nothing_and_the_same_account_connected_again_keeps_its_copies()
    {
        await ConnectAsync();

        (await _connection.DisconnectAsync(Ct)).State.ShouldBe(PersonalOneDriveStates.NotConnected);
        (await Should.ThrowAsync<OneDriveException>(() => _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct))).Message.ShouldBe(PersonalOneDriveTokens.NotConnected);

        _clock.Now += TimeSpan.FromMinutes(1);
        await ConnectAsync();
        _store.CopiedAgain.ShouldBe(1);
    }

    [Fact]
    public async Task A_server_set_up_for_the_hospitals_microsoft_365_connects_no_personal_account()
    {
        var connection = Connection(FakeGraph.Options());

        (await connection.StatusAsync(Admin, Ct)).State.ShouldBe(PersonalOneDriveStates.Off);
        (await connection.StartAsync(Admin, "Asha", Ct)).IsFailure.ShouldBeTrue();
        _graph.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void A_personal_account_needs_the_app_registration_alone_in_the_settings()
    {
        var copy = FakeGraph.PersonalOptions().Value.DocumentCopy;
        (copy.IsPersonal, copy.Problems().Count).ShouldBe((true, 0));

        copy.ClientId = "not-a-guid";
        copy.Problems().ShouldHaveSingleItem().ShouldContain("ClientId");

        copy.ClientId = null;
        (copy.Enabled, copy.IsPersonal).ShouldBe((false, false));
        PersonalOneDrive.SettingProblem("Documents.OneDrive.Secret").ShouldNotBeNull("no one writes the sign-in through the settings");
        PersonalOneDrive.SettingProblem("backup.offsite.secret").ShouldBeNull();
    }

    [Fact]
    public void System_health_says_it_is_not_connected_has_ended_or_is_due_for_a_sign_in()
    {
        var now = _clock.Now;
        var waiting = new DocumentCopyCounts(3, 0, 0, null);
        var account = new PersonalOneDriveAccount { RefreshToken = "refresh", ConnectedAt = now.AddDays(-10) };

        var never = DocumentCopyWarnings.PersonalWarnings(waiting, null, null, null, now).ShouldHaveSingleItem();
        (never.Code, never.Severity).ShouldBe((DocumentCopyWarnings.DisconnectedCode, "warning"));

        var ended = DocumentCopyWarnings.PersonalWarnings(waiting, null, account, "invalid_grant", now).ShouldHaveSingleItem();
        (ended.Code, ended.Severity).ShouldBe((DocumentCopyWarnings.DisconnectedCode, "critical"));
        ended.Message.ShouldContain("3 document(s) are on this server alone. (invalid_grant)");
        ended.Message.ShouldContain("Documents in OneDrive");

        DocumentCopyWarnings.PersonalWarnings(DocumentCopyCounts.None, null, account, null, now).ShouldBeEmpty("no certificate to speak of");
        var full = new DocumentCopyHealth.Failing(now.AddMinutes(-20), OneDriveFailure.Full, "507");
        DocumentCopyWarnings.PersonalWarnings(waiting, full, account, null, now).ShouldHaveSingleItem().Message.ShouldContain("The personal OneDrive is full");
        var none = new OneDriveSpaceLook(new OneDriveSpace(5 * Gigabyte, 0), null, new DocumentSizes(5 * Gigabyte, 1, 1));
        DocumentCopyWarnings.PersonalWarnings(waiting, full, account, null, now, none).ShouldHaveSingleItem().Code.ShouldBe(DocumentCopyWarnings.FailingCode, "said once");
        DocumentCopyWarnings.PersonalWarnings(DocumentCopyCounts.None, null, account, null, now, none).ShouldHaveSingleItem().Code.ShouldBe(DocumentCopyWarnings.SpaceLowCode);

        DocumentCopyWarnings.PersonalWarnings(DocumentCopyCounts.None, null, account with { ConnectedAt = now.AddDays(-331) }, null, now)
            .ShouldHaveSingleItem().Code.ShouldBe(DocumentCopyWarnings.SignInDueCode);
    }

    [Fact]
    public async Task It_says_how_much_storage_is_left_and_when_it_fills()
    {
        await ConnectAsync();
        var roomy = await _connection.StatusAsync(Admin, Ct);
        (roomy.SpaceTotal, roomy.SpaceLeft, roomy.SpaceProblem).ShouldBe((5 * Gigabyte, 4 * Gigabyte, null));

        // Looked at again a quarter of an hour later, as the background copy does: a gigabyte a week leaves six days.
        _health.DueForSpaceLook().ShouldBeFalse();
        _clock.Now += PersonalOneDriveSpace.LookEvery;
        _health.DueForSpaceLook().ShouldBeTrue();
        _graph.Storage = (5 * Gigabyte, 900 * Megabyte);
        _store.Sizes = new DocumentSizes(4 * Gigabyte, 0, Gigabyte);
        await _connection.LookAtSpaceAsync(Ct);
        (await _connection.StatusAsync(Admin, Ct)).SpaceProblem.ShouldNotBeNull()
            .ShouldStartWith("The personal OneDrive has 900 MB of its 5.0 GB left, enough for about 6 days at the last week's rate.");

        // Given more storage, it is simply seen: nothing is connected again.
        _graph.Storage = (100 * Gigabyte, 95 * Gigabyte);
        await _connection.LookAtSpaceAsync(Ct);
        (await _connection.StatusAsync(Admin, Ct)).SpaceProblem.ShouldBeNull();

        _graph.Storage = null;
        await _connection.LookAtSpaceAsync(Ct);
        var unseen = await _connection.StatusAsync(Admin, Ct);
        unseen.SpaceLeft.ShouldBeNull();
        unseen.SpaceProblem.ShouldNotBeNull().ShouldContain("HC360's copies take about 4.0 GB");

        // The internet down says nothing of the storage: what was last seen stays.
        _graph.Storage = (5 * Gigabyte, 4 * Gigabyte);
        await _connection.LookAtSpaceAsync(Ct);
        _graph.Offline = true;
        await _connection.LookAtSpaceAsync(Ct);
        (await _connection.StatusAsync(Admin, Ct)).SpaceLeft.ShouldBe(4 * Gigabyte);
    }

    [Theory]
    [InlineData(5120, 4096, 0, 0, null)] // room, and nothing saved in the last week
    [InlineData(5120, 1000, 0, 0, "warning")] // under a fifth
    [InlineData(5120, 200, 0, 0, "critical")] // under a twentieth
    [InlineData(5120, 5000, 0, 1750, "warning")] // 250 MB a day: 20 days
    [InlineData(5120, 1500, 0, 1750, "critical")] // 6 days
    [InlineData(1048576, 40960, 0, 700, null)] // 40 GB of 1 TB, at 100 MB a day: over a year
    [InlineData(5120, 4096, 6000, 0, "critical")] // the documents that wait do not fit
    [InlineData(5120, 0, 0, 0, "critical")]
    public void The_storage_is_said_to_fill_in_time(int total, int remaining, int waiting, int lastWeek, string? severity)
    {
        var look = new OneDriveSpaceLook(new OneDriveSpace(total * Megabyte, remaining * Megabyte), null, new DocumentSizes(0, waiting * Megabyte, lastWeek * Megabyte));

        var warning = PersonalOneDriveSpace.Warning(look);

        warning?.Severity.ShouldBe(severity);
        (warning is null).ShouldBe(severity is null);
    }

    [Fact]
    public async Task A_full_onedrive_is_told_from_a_refusal_and_takes_copies_again_once_there_is_room()
    {
        await ConnectAsync();
        _graph.Interfere = r => r.Method == HttpMethod.Put ? FakeGraph.Error(HttpStatusCode.Forbidden, "quotaLimitReached", "Quota limit reached.") : null;
        var copier = new DocumentCopier(_folder, new DocumentCopySignal(), _health, FakeGraph.PersonalOptions(), NullLogger<DocumentCopier>.Instance);

        (await copier.CopyAsync("2026/12/a.bin", new byte[] { 1 }, budget: null, Ct)).Failure.ShouldBe(OneDriveFailure.Full);
        var status = await _connection.StatusAsync(Admin, Ct);
        status.State.ShouldBe(PersonalOneDriveStates.Connected);
        status.Problem.ShouldNotBeNull().ShouldContain("The personal OneDrive is full");

        _graph.Interfere = null;
        (await copier.CopyAsync("2026/12/a.bin", new byte[] { 1 }, budget: null, Ct)).Copied.ShouldBeTrue("with nothing connected again");
        (await _connection.StatusAsync(Admin, Ct)).Problem.ShouldBeNull();
    }

    [Fact]
    public async Task A_folder_microsoft_does_not_open_at_once_is_said_until_it_does()
    {
        _graph.Interfere = r => r.RequestUri!.AbsolutePath.StartsWith("/v1.0/me/", StringComparison.Ordinal)
            ? FakeGraph.Error(HttpStatusCode.Forbidden, "accessDenied", "Database Is Read Only")
            : null;
        await ConnectAsync();

        var refused = await _connection.StatusAsync(Admin, Ct);
        refused.State.ShouldBe(PersonalOneDriveStates.Connected);
        refused.Problem.ShouldNotBeNull().ShouldContain("Database Is Read Only");
        refused.Problem.ShouldContain("Documents in a personal OneDrive");
        refused.SpaceProblem.ShouldBeNull("that copies fail says it");

        _graph.Interfere = null;
        await _folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct);
        _health.Reached();
        (await _connection.StatusAsync(Admin, Ct)).Problem.ShouldBeNull();
    }

    /// <summary>Connects as an administrator does, <paramref name="account"/>'s owner using the code at Microsoft's page.</summary>
    private async Task ConnectAsync(string account = Owner)
    {
        _graph.CodeUsedBy = account;
        (await _connection.StartAsync(Admin, "Asha", Ct)).IsSuccess.ShouldBeTrue();
        await _connection.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    private PersonalOneDriveConnection Connection(IOptions<PlatformOptions> options) =>
        new(options, _graph.Clients(), _store, _tokens, _folder, new DocumentCopySignal(), _health, _clock, NullLogger<PersonalOneDriveConnection>.Instance);

    /// <summary>What the database keeps, in memory.</summary>
    private sealed class MemoryStore : IPersonalOneDriveStore
    {
        public PersonalOneDriveAccount? Account { get; private set; }

        public int CopiedAgain { get; private set; }

        public List<AuditEntry> Audited { get; } = [];

        public Task<PersonalOneDriveAccount?> ReadAsync(CancellationToken ct) => Task.FromResult(Account);

        public Task SaveAsync(PersonalOneDriveAccount account, CancellationToken ct)
        {
            Account = account;
            return Task.CompletedTask;
        }

        public Task<bool> RenewAsync(PersonalOneDriveAccount account, CancellationToken ct)
        {
            Account = account;
            return Task.FromResult(true);
        }

        public Task<int> CopyAgainAsync(DateTimeOffset since, CancellationToken ct)
        {
            CopiedAgain++;
            return Task.FromResult(0);
        }

        public Task<int> WaitingAsync(CancellationToken ct) => Task.FromResult(0);

        public DocumentSizes Sizes { get; set; } = new(0, 0, 0);

        public Task<DocumentSizes> SizesAsync(DateTimeOffset weekAgo, CancellationToken ct) => Task.FromResult(Sizes);

        public Task AuditAsync(AuditEntry entry, CancellationToken ct)
        {
            Audited.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
