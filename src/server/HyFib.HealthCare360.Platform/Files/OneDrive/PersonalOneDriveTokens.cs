using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// Microsoft Graph access tokens for a personal account's OneDrive, from the sign-in an administrator gave HC360 once
/// (<see cref="PersonalOneDriveConnection"/>): a refresh token, exchanged for an access token about once an hour. Microsoft
/// gives a new refresh token with each, and keeps taking the earlier ones, so the newest is kept in memory and saved once a
/// day. A refresh token ends when it goes unused for months, when the account's password changes, or when its owner takes
/// HC360's permission away: then <see cref="EndedWhy"/> says so, copies fail as a sign-in that needs someone, and an
/// administrator connects the OneDrive again.
/// </summary>
internal sealed class PersonalOneDriveTokens(
    IOptions<PlatformOptions> options,
    IHttpClientFactory httpClients,
    IPersonalOneDriveStore store,
    TimeProvider time,
    ILogger<PersonalOneDriveTokens> logger) : IGraphTokens
{
    /// <summary>HC360's own folder in the account's OneDrive, and nothing else there; for as long as it is not taken back.</summary>
    public const string FolderScope = "Files.ReadWrite.AppFolder";

    public const string NotConnected =
        "HC360 is not connected to the personal OneDrive: an administrator connects it in Administration › Backups › Documents in OneDrive.";

    /// <summary>How old the refresh token kept in the database may be before a newer one replaces it.</summary>
    public static readonly TimeSpan SaveEvery = TimeSpan.FromDays(1);

    /// <summary>How long after Microsoft refused the sign-in it is asked again: each save would else ask, and wait for, the same refusal.</summary>
    public static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Access? _access;
    private Refusal? _refusal;

    /// <summary>The access token of the connection made at <see cref="ConnectedAt"/>, and the newest refresh token it came with.</summary>
    private sealed record Access(DateTimeOffset ConnectedAt, string Token, DateTimeOffset Until, string RefreshToken);

    /// <summary>Microsoft's refusal of the connection made at <see cref="ConnectedAt"/>.</summary>
    private sealed record Refusal(DateTimeOffset ConnectedAt, DateTimeOffset At, string Why);

    /// <summary>Where a personal account signs in: Microsoft's endpoint for personal accounts alone.</summary>
    public static string Endpoint(DocumentCopyOptions copy, string name) => $"{copy.LoginHost.TrimEnd('/')}/consumers/oauth2/v2.0/{name}";

    /// <summary>Why Microsoft no longer takes <paramref name="account"/>'s sign-in; null while it does, as far as is known.</summary>
    public string? EndedWhy(PersonalOneDriveAccount account) =>
        Volatile.Read(ref _refusal) is { } refusal && refusal.ConnectedAt == account.ConnectedAt ? refusal.Why : null;

    public async Task<string> GetAsync(bool refresh, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var account = await store.ReadAsync(ct);
            if (account is not { Connected: true })
            {
                throw new OneDriveException(OneDriveFailure.Credentials, NotConnected);
            }

            var copy = options.Value.DocumentCopy;
            if (!string.Equals(account.ClientId, copy.ClientId?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new OneDriveException(OneDriveFailure.Credentials,
                    "The personal OneDrive was connected through another app registration than the one HC360 is set up with now: connect it again.");
            }

            var now = time.GetUtcNow();
            var access = _access?.ConnectedAt == account.ConnectedAt ? _access : null;
            if (!refresh && access is not null && now < access.Until)
            {
                return access.Token;
            }

            if (_refusal is { } refusal && refusal.ConnectedAt == account.ConnectedAt && now - refusal.At < AskAgainAfter)
            {
                throw new OneDriveException(OneDriveFailure.Credentials, refusal.Why);
            }

            return await FetchAsync(copy, account, access?.RefreshToken ?? account.RefreshToken!, now, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> FetchAsync(DocumentCopyOptions copy, PersonalOneDriveAccount account, string refreshToken, DateTimeOffset now, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = account.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = $"{FolderScope} offline_access",
        });
        var (status, body) = await GraphTokens.PostAsync(httpClients, Endpoint(copy, "token"), form, ct);
        if (!GraphTokens.IsSuccess(status))
        {
            var why = $"Microsoft no longer takes HC360's sign-in to the personal OneDrive ({(int)status}): {GraphTokens.TokenError(body)}";
            if (GraphTokens.FailureOf(status) is not OneDriveFailure.Credentials)
            {
                throw new OneDriveException(OneDriveFailure.Unreachable, $"Microsoft's sign-in service is busy ({(int)status}).");
            }

            _access = null;
            Volatile.Write(ref _refusal, new Refusal(account.ConnectedAt, now, why));
            throw new OneDriveException(OneDriveFailure.Credentials, why);
        }

        var (token, seconds) = GraphTokens.ReadToken(body);
        if (string.IsNullOrEmpty(token))
        {
            throw new OneDriveException(OneDriveFailure.Unreachable, "Microsoft answered HC360's sign-in without an access token.");
        }

        var newest = PersonalSignInAnswer.Text(body, "refresh_token") ?? refreshToken;
        _access = new Access(account.ConnectedAt, token, GraphTokens.KeptUntil(now, seconds), newest);
        Volatile.Write(ref _refusal, null);
        if (newest != account.RefreshToken && now - account.RenewedAt >= SaveEvery)
        {
            await SaveAsync(account with { RefreshToken = newest, RenewedAt = now }, ct);
        }

        return token;
    }

    /// <summary>Saves the newer refresh token. The copy goes on when it cannot be saved: Microsoft still takes the earlier one.</summary>
    private async Task SaveAsync(PersonalOneDriveAccount account, CancellationToken ct)
    {
        try
        {
            await store.RenewAsync(account, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "HC360's newer sign-in to the personal OneDrive could not be saved: the one saved before still works, and it is saved next time");
        }
    }
}

/// <summary>What Microsoft's sign-in service answered, read leniently: a part that is missing, or of another kind, is null.</summary>
internal static class PersonalSignInAnswer
{
    public static JsonObject? Read(string body)
    {
        try
        {
            return JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Text(string body, string name) => Text(Read(body), name);

    public static string? Text(JsonObject? answer, string name) =>
        answer?[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    public static int? Number(JsonObject? answer, string name) =>
        answer?[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
}
