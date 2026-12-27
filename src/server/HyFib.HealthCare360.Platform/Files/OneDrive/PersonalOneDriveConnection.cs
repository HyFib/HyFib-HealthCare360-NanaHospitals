using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>How the connection to a personal account's OneDrive stands, for Administration › Backups and System health.</summary>
/// <param name="State">One of <see cref="PersonalOneDriveStates"/>.</param>
/// <param name="Account">The account's e-mail address, once connected.</param>
/// <param name="ConnectedAt">When it was last connected.</param>
/// <param name="ConnectedBy">The administrator who connected it.</param>
/// <param name="UserCode">While connecting, for the administrator who asked for it alone: the code to type at <paramref name="VerificationUri"/>.</param>
/// <param name="VerificationUri">While connecting: Microsoft's page for the code.</param>
/// <param name="CodeExpiresAt">While connecting: when the code runs out.</param>
/// <param name="Problem">What is wrong: why the connection ended, why the last try to connect did not work, or why copies fail now.</param>
/// <param name="Waiting">The documents on this server alone.</param>
/// <param name="ReachedAt">When OneDrive last took a copy, or answered a check, since HC360 started.</param>
/// <param name="SpaceTotal">While connected: the account's storage in bytes, when Microsoft says it.</param>
/// <param name="SpaceLeft">While connected: how many of them are left.</param>
/// <param name="SpaceProblem">While connected: that the storage fills, or cannot be seen, and what to do; null while there is room.</param>
public sealed record PersonalOneDriveStatusDto(
    string State,
    string? Account,
    DateTimeOffset? ConnectedAt,
    string? ConnectedBy,
    string? UserCode,
    string? VerificationUri,
    DateTimeOffset? CodeExpiresAt,
    string? Problem,
    int Waiting,
    DateTimeOffset? ReachedAt,
    long? SpaceTotal = null,
    long? SpaceLeft = null,
    string? SpaceProblem = null);

/// <summary>The states of <see cref="PersonalOneDriveStatusDto.State"/>.</summary>
public static class PersonalOneDriveStates
{
    /// <summary>HC360 is not set up to copy to a personal account's OneDrive.</summary>
    public const string Off = "off";

    public const string NotConnected = "not_connected";

    /// <summary>A code waits to be typed at Microsoft's page.</summary>
    public const string Connecting = "connecting";

    public const string Connected = "connected";

    /// <summary>Microsoft no longer takes the sign-in: it must be made again.</summary>
    public const string Ended = "ended";
}

/// <summary>
/// Connects HC360 to a personal account's OneDrive, for a hospital without Microsoft 365. An administrator starts it in
/// HC360, which asks Microsoft for a short code (the OAuth 2.0 device authorization grant, RFC 8628) and shows it; the
/// administrator types the code at Microsoft's own page, signs in to the account there and agrees that HC360 keeps files in
/// its own folder. HC360 never sees the password. It then keeps the sign-in encrypted (<see cref="PersonalOneDriveStore"/>),
/// checks the folder with a file put, read back and deleted, and has every document copied again when the copies made so far
/// are somewhere else. One sign-in at a time: starting another gives up the one that waits. On the server that was asked.
/// </summary>
internal sealed class PersonalOneDriveConnection(
    IOptions<PlatformOptions> options,
    IHttpClientFactory httpClients,
    IPersonalOneDriveStore store,
    PersonalOneDriveTokens tokens,
    OneDriveFolder folder,
    DocumentCopySignal signal,
    DocumentCopyHealth health,
    TimeProvider time,
    ILogger<PersonalOneDriveConnection> logger,
    IHostApplicationLifetime? lifetime = null)
{
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    /// <summary>Who the account is (its e-mail address), a sign-in that lasts, and HC360's own folder.</summary>
    private const string Scopes = $"openid profile email offline_access {PersonalOneDriveTokens.FolderScope}";

    /// <summary>How long after the copies' OneDrive changed a save that began before may still commit: no save lasts so long.</summary>
    private static readonly TimeSpan SavesSettle = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private bool _lookedElsewhere;
    private Pending? _pending;
    private string? _problem;

    /// <summary>A sign-in that waits for the administrator at Microsoft's page.</summary>
    private sealed record Pending(
        string DeviceCode, string UserCode, string VerificationUri, DateTimeOffset ExpiresAt, TimeSpan Interval, Guid? UserId, string? UserName,
        CancellationTokenSource Stop);

    /// <summary>The wait for the administrator at Microsoft's page, which ends by itself; completed when none waits. For the tests.</summary>
    internal Task Waiting { get; private set; } = Task.CompletedTask;

    /// <summary>How it stands, for <paramref name="viewer"/>: a code that waits is shown to the administrator who asked for it alone.</summary>
    public async Task<PersonalOneDriveStatusDto> StatusAsync(Guid? viewer, CancellationToken ct)
    {
        if (!options.Value.DocumentCopy.IsPersonal)
        {
            return new PersonalOneDriveStatusDto(PersonalOneDriveStates.Off, null, null, null, null, null, null, null, 0, null);
        }

        var (account, ended) = await AccountAsync(ct);
        Pending? pending;
        string? problem;
        lock (_lock)
        {
            (pending, problem) = (_pending, _problem);
        }

        var state = pending is not null ? PersonalOneDriveStates.Connecting
            : ended is not null ? PersonalOneDriveStates.Ended
            : account is { Connected: true } ? PersonalOneDriveStates.Connected
            : PersonalOneDriveStates.NotConnected;
        var connected = state == PersonalOneDriveStates.Connected;
        var failing = connected && health.Current is { } failed ? $"{failed.Error} {DocumentCopyWarnings.PersonalAdvice(failed.Failure)}" : null;
        var look = connected ? health.Space : null;
        var mine = pending is not null && pending.UserId == viewer ? pending : null;
        return new PersonalOneDriveStatusDto(
            state, account?.Account, account?.ConnectedAt, account?.ConnectedBy, mine?.UserCode, mine?.VerificationUri, pending?.ExpiresAt,
            problem ?? ended ?? failing, await store.WaitingAsync(ct), health.ReachedAt,
            look?.Space?.Total, look?.Space?.Remaining, PersonalOneDriveSpace.Warning(look, health.Current)?.Message);
    }

    /// <summary>
    /// Looks at how much of the account's storage is left, to say in time that it fills. When Microsoft cannot be asked now
    /// (the internet, a sign-in that ended), which is said elsewhere, what was last seen stays.
    /// </summary>
    public async Task LookAtSpaceAsync(CancellationToken ct)
    {
        OneDriveSpace? space = null;
        string? unknown = null;
        try
        {
            space = await folder.SpaceAsync(ct);
        }
        catch (OneDriveException e) when (e.Failure is OneDriveFailure.Unreachable or OneDriveFailure.Credentials)
        {
            health.SawSpace(null);
            return;
        }
        catch (OneDriveException e)
        {
            unknown = e.Message.TrimEnd('.');
        }

        health.SawSpace(new OneDriveSpaceLook(space, unknown, await store.SizesAsync(time.GetUtcNow().AddDays(-7), ct)));
    }

    /// <summary>The sign-in kept, and why Microsoft no longer takes it (null while it does, and while none is kept).</summary>
    public async Task<(PersonalOneDriveAccount? Account, string? Ended)> AccountAsync(CancellationToken ct)
    {
        try
        {
            var account = await store.ReadAsync(ct);
            return (account, account is { Connected: true } ? tokens.EndedWhy(account) : null);
        }
        catch (OneDriveException e)
        {
            return (null, e.Message);
        }
    }

    /// <summary>Asks Microsoft for a code, and waits in the background for <paramref name="userName"/> to use it.</summary>
    public async Task<Result<PersonalOneDriveStatusDto>> StartAsync(Guid? userId, string? userName, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        if (!copy.IsPersonal)
        {
            return Error.Rule("documents.onedrive_not_personal",
                "HC360 is not set up to copy documents to a personal account's OneDrive: run Enable-HC360DocumentCopy.ps1 -PersonalAccount on the server first.");
        }

        Pending pending;
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = copy.ClientId!.Trim(), ["scope"] = Scopes });
            var (status, body) = await GraphTokens.PostAsync(httpClients, PersonalOneDriveTokens.Endpoint(copy, "devicecode"), form, ct);
            if (!GraphTokens.IsSuccess(status))
            {
                return Error.Rule("documents.onedrive_refused",
                    $"Microsoft did not start the sign-in ({(int)status}): {GraphTokens.TokenError(body)} Check the app registration: personal accounts allowed, and public client flows on.");
            }

            var answer = PersonalSignInAnswer.Read(body);
            if (PersonalSignInAnswer.Text(answer, "device_code") is not { } deviceCode || PersonalSignInAnswer.Text(answer, "user_code") is not { } userCode
                || PersonalSignInAnswer.Text(answer, "verification_uri") is not { } page
                || !Uri.TryCreate(page, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            {
                return Error.Rule("documents.onedrive_refused", "Microsoft answered without a code to sign in with (a proxy in the way?). Try again.");
            }

            var expires = time.GetUtcNow().AddSeconds(Math.Clamp(PersonalSignInAnswer.Number(answer, "expires_in") ?? 900, 60, 3600));
            var interval = TimeSpan.FromSeconds(Math.Clamp(PersonalSignInAnswer.Number(answer, "interval") ?? 5, 0, 60));
            var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime?.ApplicationStopping ?? CancellationToken.None);
            pending = new Pending(deviceCode, userCode, page, expires, interval, userId, userName, stop);
        }
        catch (OneDriveException e)
        {
            return Error.Rule("documents.onedrive_unreachable", $"{e.Message} Check the server's internet connection, then try again.");
        }

        await store.AuditAsync(new AuditEntry(AuditCategories.Admin, "documents.onedrive_connecting", "Started connecting HC360 to a personal OneDrive"), ct);
        lock (_lock)
        {
            _pending?.Stop.Cancel();
            (_pending, _problem) = (pending, null);
            Waiting = Task.Run(() => WaitAsync(pending), CancellationToken.None);
        }

        return await StatusAsync(userId, ct);
    }

    /// <summary>
    /// Has the copies that are not where documents are copied now made again: when HC360 starts, and for an hour after
    /// another account was connected, as a copy under way then, or a save not yet committed, went to the earlier one; and,
    /// once the hospital's own Microsoft 365 takes the place of a personal account, all of them, and the account's sign-in
    /// is forgotten.
    /// </summary>
    public async Task CopyAgainWhatIsElsewhereAsync(CancellationToken ct)
    {
        var personal = options.Value.DocumentCopy.IsPersonal;
        if (_lookedElsewhere && !personal)
        {
            return;
        }

        var (account, _) = await AccountAsync(ct);
        if (account?.CopiesSince is { } since)
        {
            var now = time.GetUtcNow();
            if (!personal)
            {
                var again = await store.CopyAgainAsync(now, ct);
                await store.SaveAsync(new PersonalOneDriveAccount(), ct);
                await store.AuditAsync(new AuditEntry(AuditCategories.Admin, "documents.onedrive_replaced", "Forgot the personal OneDrive: documents are copied to the hospital's own")
                {
                    Details = new { account.Account, CopiedAgain = again },
                    Severity = AuditSeverity.Warning,
                }, ct);
            }
            else if (!_lookedElsewhere || now - since < SavesSettle)
            {
                await store.CopyAgainAsync(since, ct);
            }
        }

        _lookedElsewhere = true;
    }

    /// <summary>
    /// Forgets the sign-in: documents are kept on this server alone from now on. The copies made stay in the OneDrive, and
    /// Microsoft's record of the permission stays with the account, whose owner takes it away there.
    /// </summary>
    public async Task<PersonalOneDriveStatusDto> DisconnectAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _pending?.Stop.Cancel();
            (_pending, _problem) = (null, null);
        }

        var (account, _) = await AccountAsync(ct);
        await store.SaveAsync((account ?? new PersonalOneDriveAccount()) with { RefreshToken = null }, ct);
        health.ForgetSpace();
        await store.AuditAsync(new AuditEntry(AuditCategories.Admin, "documents.onedrive_disconnected", "Disconnected HC360 from the personal OneDrive")
        {
            Details = new { account?.Account },
            Severity = AuditSeverity.Warning,
        }, ct);
        return await StatusAsync(viewer: null, ct);
    }

    /// <summary>Asks Microsoft, as often as it allows, whether the code was used, until it was, was declined, or ran out.</summary>
    private async Task WaitAsync(Pending pending)
    {
        var stop = pending.Stop.Token;
        try
        {
            var interval = pending.Interval;
            while (time.GetUtcNow() < pending.ExpiresAt)
            {
                await Task.Delay(interval, time, stop);
                var (done, slower, problem) = await AskAsync(pending, stop);
                if (done)
                {
                    End(pending, problem);
                    return;
                }

                interval += slower ? TimeSpan.FromSeconds(5) : TimeSpan.Zero;
            }

            End(pending, "The code ran out before it was used at Microsoft's page. Connect again for a new one.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Another sign-in was started, it was disconnected, or HC360 stops.
            End(pending, null);
        }
        catch (Exception e)
        {
            logger.LogError(e, "The sign-in to the personal OneDrive failed for a reason HC360 does not know");
            End(pending, $"The sign-in could not be finished: {e.Message} Connect again.");
        }
        finally
        {
            pending.Stop.Dispose();
        }
    }

    /// <summary>One question to Microsoft: whether the sign-in is over, whether to ask less often, and what went wrong, if it did.</summary>
    private async Task<(bool Done, bool Slower, string? Problem)> AskAsync(Pending pending, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = copy.ClientId!.Trim(),
            ["grant_type"] = DeviceGrant,
            ["device_code"] = pending.DeviceCode,
        });
        System.Net.HttpStatusCode status;
        string body;
        try
        {
            (status, body) = await GraphTokens.PostAsync(httpClients, PersonalOneDriveTokens.Endpoint(copy, "token"), form, ct);
        }
        catch (OneDriveException)
        {
            // The internet is down for a moment: the code is still good.
            return (false, false, null);
        }

        if (GraphTokens.IsSuccess(status))
        {
            return (true, false, await KeepAsync(pending, body, ct));
        }

        return PersonalSignInAnswer.Text(body, "error") switch
        {
            "authorization_pending" => (false, false, null),
            "slow_down" => (false, true, null),
            "authorization_declined" or "access_denied" => (true, false, "The sign-in was declined at Microsoft's page, so nothing is connected."),
            "expired_token" => (true, false, "The code ran out before it was used at Microsoft's page. Connect again for a new one."),
            _ when GraphTokens.FailureOf(status) is OneDriveFailure.Unreachable => (false, true, null),
            _ => (true, false, $"Microsoft refused the sign-in ({(int)status}): {GraphTokens.TokenError(body)}"),
        };
    }

    /// <summary>Keeps the sign-in Microsoft gave, and checks the folder with it. What is wrong, or null.</summary>
    private async Task<string?> KeepAsync(Pending pending, string body, CancellationToken ct)
    {
        var answer = PersonalSignInAnswer.Read(body);
        if (PersonalSignInAnswer.Text(answer, "refresh_token") is not { } refreshToken)
        {
            return "Microsoft gave a sign-in that does not last, so nothing is connected. Check that the app registration allows public client flows, then connect again.";
        }

        if (PersonalSignInAnswer.Text(answer, "scope") is { } granted && !granted.Contains(PersonalOneDriveTokens.FolderScope, StringComparison.OrdinalIgnoreCase))
        {
            return "The account did not let HC360 keep files in its own folder, so nothing is connected. Connect again, and agree to it at Microsoft's page.";
        }

        var copy = options.Value.DocumentCopy;
        var claims = Claims(PersonalSignInAnswer.Text(answer, "id_token"));
        var now = time.GetUtcNow();
        var account = new PersonalOneDriveAccount
        {
            RefreshToken = refreshToken,
            ClientId = copy.ClientId!.Trim(),
            Folder = copy.Folder,
            Subject = PersonalSignInAnswer.Text(claims, "sub"),
            Account = PersonalSignInAnswer.Text(claims, "email") ?? PersonalSignInAnswer.Text(claims, "preferred_username"),
            ConnectedAt = now,
            ConnectedBy = pending.UserName,
            RenewedAt = now,
        };
        var (before, _) = await AccountAsync(ct);
        var again = 0;
        if (account.KeepsCopiesOf(before))
        {
            await store.SaveAsync(account with { CopiesSince = before!.CopiesSince }, ct);
        }
        else
        {
            // Copies made so far are elsewhere (another account, another app's folder, the hospital's Microsoft 365), or none
            // were made: every document is copied to this one. Saved with the time twice: from the first on, HC360 stopped
            // here makes them again when it starts; from the second on, no copy begins with the earlier account's sign-in.
            await store.SaveAsync(account with { CopiesSince = now }, ct);
            var since = time.GetUtcNow();
            await store.SaveAsync(account with { CopiesSince = since }, ct);
            again = await store.CopyAgainAsync(since, ct);
        }

        await store.AuditAsync(new AuditEntry(AuditCategories.Admin, "documents.onedrive_connected", "Connected HC360 to a personal OneDrive, where documents are copied")
        {
            UserId = pending.UserId,
            UserName = pending.UserName,
            Details = new { account.Account, CopiedAgain = again },
            Severity = AuditSeverity.Warning,
        }, ct);

        var problem = await CheckAsync(ct);
        health.ForgetSpace();
        await LookAtSpaceAsync(ct);
        signal.Raise();
        return problem;
    }

    /// <summary>Puts a file in the folder, reads it back and deletes it: OneDrive takes HC360's copies and gives them back.</summary>
    private async Task<string?> CheckAsync(CancellationToken ct)
    {
        var path = $"check/{Environment.MachineName}-{Guid.NewGuid():N}.bin";
        var sent = RandomNumberGenerator.GetBytes(4096);
        try
        {
            var put = await folder.PutAsync(path, sent, ct);
            var back = await folder.ReadAsync(path, ct);
            await folder.DeleteAsync(path, ct);
            if (put.Size != sent.Length || !string.Equals(put.QuickXorHash, QuickXorHash.Of(sent), StringComparison.Ordinal)
                || back is null || !back.AsSpan().SequenceEqual(sent))
            {
                return "Connected, but the OneDrive gave a test file back otherwise than HC360 sent it, so HC360 cannot check its copies there.";
            }

            health.Reached();
            return null;
        }
        catch (OneDriveException e)
        {
            // The screen says it for as long as it lasts: the background copy tries again, and a connection only just made
            // may take Microsoft a while to open.
            health.Failed(e.Failure, e.Message);
            return null;
        }
    }

    /// <summary>The wait is over: the screen shows <paramref name="problem"/>, or that it is connected.</summary>
    private void End(Pending pending, string? problem)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_pending, pending))
            {
                (_pending, _problem) = (null, problem);
            }
        }
    }

    /// <summary>
    /// The claims of the ID token, which say whose account it is. Its signature is not checked: it came straight from
    /// Microsoft's own endpoint over TLS, in answer to HC360's question (OpenID Connect Core, 3.1.3.7), and is used to name
    /// the account to the administrator and to tell one account from another, never to let anyone in.
    /// </summary>
    private static JsonObject? Claims(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: 3 } || !Base64Url.IsValid(parts[1]))
        {
            return null;
        }

        return PersonalSignInAnswer.Read(System.Text.Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1])));
    }
}

/// <summary>
/// Administration › Backups › Documents in OneDrive: how the connection to a personal account's OneDrive stands, for whoever
/// runs the backups, and connecting and disconnecting it, for a holder of <c>admin.system.manage</c>. The code Microsoft
/// gives is shown to the administrator who asked for it alone, and is not kept for a retried request.
/// </summary>
internal static class PersonalOneDriveEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin/documents/onedrive").WithTags("Administration").RequirePermission(PlatformPermissions.BackupsManage);

        group.MapGet("/", async (PersonalOneDriveConnection connection, ICurrentUser user, CancellationToken ct) =>
            TypedResults.Ok(await connection.StatusAsync(user.UserId, ct)));
        group.MapPost("/connect", async (PersonalOneDriveConnection connection, ICurrentUser user, CancellationToken ct) =>
                (await connection.StartAsync(user.UserId, user.DisplayName ?? user.UserName, ct)).ToOk())
            .RequirePermission(PlatformPermissions.SystemManage)
            .WithoutStoredResponse();
        group.MapPost("/disconnect", async (PersonalOneDriveConnection connection, CancellationToken ct) =>
                TypedResults.Ok(await connection.DisconnectAsync(ct)))
            .RequirePermission(PlatformPermissions.SystemManage);
    }
}
