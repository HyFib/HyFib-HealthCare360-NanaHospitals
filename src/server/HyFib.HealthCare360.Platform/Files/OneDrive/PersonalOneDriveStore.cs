using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The sign-in an administrator gave HC360 to a personal account's OneDrive, as HC360 keeps it: encrypted with the
/// hospital's keys, in the database (<see cref="PersonalOneDrive.SettingKey"/>), so a backup carries it and a rebuilt
/// server can still read the copies. It holds no password: Microsoft never gives HC360 one.
/// </summary>
internal sealed record PersonalOneDriveAccount
{
    /// <summary>What HC360 asks Microsoft for access tokens with; null once disconnected.</summary>
    public string? RefreshToken { get; init; }

    /// <summary>The app registration it was given to, whose app folder the copies are in.</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>The folder in the app folder the copies are in.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>Microsoft's own name for the account, to this app registration: the same each time it signs in.</summary>
    public string? Subject { get; init; }

    /// <summary>The account's e-mail address, for people to recognise it by.</summary>
    public string? Account { get; init; }

    public DateTimeOffset ConnectedAt { get; init; }

    /// <summary>Since when copies go to this account, app and folder: one sent before is somewhere else, and is made again.</summary>
    public DateTimeOffset? CopiesSince { get; init; }

    /// <summary>The administrator who connected it.</summary>
    public string? ConnectedBy { get; init; }

    /// <summary>When <see cref="RefreshToken"/> was given: Microsoft gives a new one with each access token.</summary>
    public DateTimeOffset RenewedAt { get; init; }

    public bool Connected => !string.IsNullOrEmpty(RefreshToken);

    /// <summary>Whether documents copied under <paramref name="other"/> are where this one's copies go: the same account, app and folder.</summary>
    public bool KeepsCopiesOf(PersonalOneDriveAccount? other) =>
        other is not null && Subject is not null && string.Equals(Subject, other.Subject, StringComparison.Ordinal)
        && string.Equals(ClientId, other.ClientId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Folder, other.Folder, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The setting the sign-in is kept in.</summary>
internal static class PersonalOneDrive
{
    /// <summary>A secret key (<see cref="SecretSettingKeys"/>): its value is always stored encrypted, and never shown.</summary>
    public const string SettingKey = "documents.onedrive.secret";

    /// <summary>Why the settings API may not change <paramref name="key"/>; null for any other key.</summary>
    public static string? SettingProblem(string key) =>
        string.Equals(key, SettingKey, StringComparison.OrdinalIgnoreCase)
            ? "HC360 keeps its sign-in to OneDrive here itself. Connect or disconnect the OneDrive in Administration › Backups › Documents in OneDrive."
            : null;
}

/// <summary>What the personal account's connection keeps and changes in the database, each call in a unit of work of its own.</summary>
internal interface IPersonalOneDriveStore
{
    /// <summary>The sign-in kept, or null when none ever was.</summary>
    /// <exception cref="OneDriveException">It is kept, but cannot be opened with this server's keys.</exception>
    Task<PersonalOneDriveAccount?> ReadAsync(CancellationToken ct);

    Task SaveAsync(PersonalOneDriveAccount account, CancellationToken ct);

    /// <summary>
    /// Keeps the newer refresh token of <paramref name="account"/>, unless the OneDrive was connected again or disconnected
    /// meanwhile: false then, and nothing changes.
    /// </summary>
    Task<bool> RenewAsync(PersonalOneDriveAccount account, CancellationToken ct);

    /// <summary>Has every document whose copy was sent before <paramref name="since"/> copied again: that copy is somewhere else. How many.</summary>
    Task<int> CopyAgainAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>The documents on this server alone.</summary>
    Task<int> WaitingAsync(CancellationToken ct);

    /// <summary>What the documents take: copied, waiting, and saved since <paramref name="weekAgo"/>.</summary>
    Task<DocumentSizes> SizesAsync(DateTimeOffset weekAgo, CancellationToken ct);

    Task AuditAsync(AuditEntry entry, CancellationToken ct);
}

/// <summary>
/// The store over the settings (<see cref="ISettingsService"/>) and the documents' rows. The document copy asks for a token
/// from inside a save's transaction, so each call has a scope, and so a database context, of its own. What it writes is
/// bookkeeping (<see cref="HospitalDbContext.CommitLocally"/>), as the background copy's is.
/// </summary>
internal sealed class PersonalOneDriveStore(IServiceScopeFactory scopes) : IPersonalOneDriveStore
{
    public async Task<PersonalOneDriveAccount?> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<ISettingsService>()
                .GetAsync<PersonalOneDriveAccount>(PersonalOneDrive.SettingKey, facilityId: null, ct);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            throw new OneDriveException(OneDriveFailure.Credentials,
                "HC360's sign-in to the personal OneDrive cannot be opened with this server's keys: connect it again.", e);
        }
    }

    public async Task SaveAsync(PersonalOneDriveAccount account, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        using var bookkeeping = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().CommitLocally();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>()
            .SetAsync(PersonalOneDrive.SettingKey, account, facilityId: null, secret: true, ct);
    }

    public async Task<bool> RenewAsync(PersonalOneDriveAccount account, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        using var bookkeeping = db.CommitLocally();

        // The version first, then what it holds: a change after that is refused by the version.
        var version = await SettingVersions.OfAsync(db, PersonalOneDrive.SettingKey, facilityId: null, ct);
        var kept = await settings.GetAsync<PersonalOneDriveAccount>(PersonalOneDrive.SettingKey, facilityId: null, ct);
        if (kept is not { Connected: true } || kept.ConnectedAt != account.ConnectedAt)
        {
            return false;
        }

        try
        {
            await settings.SetAsync(PersonalOneDrive.SettingKey, account, facilityId: null, secret: true, version, ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    public async Task<int> CopyAgainAsync(DateTimeOffset since, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        using var bookkeeping = db.CommitLocally();
        return await Documents(db)
            .Where(f => f.CopiedAt < since)
            .ExecuteUpdateAsync(set => set
                .SetProperty(f => f.CopiedAt, (DateTimeOffset?)null)
                .SetProperty(f => f.CopyHash, (string?)null)
                .SetProperty(f => f.CopyAttempts, 0)
                .SetProperty(f => f.CopyError, (string?)null), ct);
    }

    public async Task<int> WaitingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Documents(scope.ServiceProvider.GetRequiredService<HospitalDbContext>()).CountAsync(f => f.CopiedAt == null, ct);
    }

    public async Task<DocumentSizes> SizesAsync(DateTimeOffset weekAgo, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var documents = Documents(scope.ServiceProvider.GetRequiredService<HospitalDbContext>());
        return new DocumentSizes(
            await documents.Where(f => f.CopiedAt != null).SumAsync(f => f.SizeBytes, ct),
            await documents.Where(f => f.CopiedAt == null).SumAsync(f => f.SizeBytes, ct),
            await documents.Where(f => f.CreatedAt >= weekAgo).SumAsync(f => f.SizeBytes, ct));
    }

    public async Task AuditAsync(AuditEntry entry, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLogger>().WriteAsync(entry, ct);
    }

    /// <summary>Every document, those of every facility and those deleted (kept for retention) too, as the background copy reads them.</summary>
    private static IQueryable<StoredFile> Documents(HospitalDbContext db) =>
        db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]);
}
