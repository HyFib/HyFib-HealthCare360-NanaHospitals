using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace HyFib.HealthCare360.Platform.Settings;

/// <summary>
/// Runtime-configurable setting (JSON). Facility rows override global rows. Secret settings (integration
/// credentials) are encrypted with <see cref="IFieldProtector"/> and never returned in clear text.
/// Keys use dotted names: <c>integrations.sms</c>, <c>integrations.sms.secret</c>, <c>ui.theme</c>, <c>features.telehealth</c>.
/// </summary>
public sealed class SystemSetting : AuditableEntity
{
    public Guid? FacilityId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = "null";
    public bool IsSecret { get; set; }
    public string? Description { get; set; }
}

internal sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> b)
    {
        b.ToTable("system_settings", "platform");
        b.Property(x => x.Key).HasMaxLength(128);
        b.Property(x => x.Value).HasColumnType("jsonb");
        b.Property(x => x.Description).HasMaxLength(300);
        b.HasIndex(x => new { x.Key, x.FacilityId }).IsUnique().AreNullsDistinct(false);
    }
}

/// <summary>Naming rules for settings that hold credentials.</summary>
public static class SecretSettingKeys
{
    /// <summary>
    /// Keys ending in <c>.secret</c> (<c>integrations.sms.secret</c>, <c>ai.anthropic.secret</c>) hold credentials and are
    /// always stored encrypted, whatever the caller asks for (SRS §5).
    /// </summary>
    public static bool IsSecret(string key) => key.EndsWith(".secret", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// How a secret setting's value is kept: its JSON encrypted with <see cref="IFieldProtector"/>, stored as a JSON string.
/// The settings store keeps credentials so, and a change to one waiting for a second administrator holds its value the
/// same way (<see cref="SettingChanges"/>).
/// </summary>
public static class SecretSettingValues
{
    public static string Protect(IFieldProtector protector, string json)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return JsonSerializer.Serialize(protector.Protect(json));
    }

    public static string? Unprotect(IFieldProtector protector, string stored)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return protector.Unprotect(JsonSerializer.Deserialize<string>(stored));
    }
}

public interface ISettingsService
{
    /// <summary>Facility value if present, else the global value, else <c>default</c>.</summary>
    Task<T?> GetAsync<T>(string key, Guid? facilityId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the value, encrypted when <paramref name="secret"/> is set or the key is a <see cref="SecretSettingKeys">secret key</see>;
    /// a secret key is never stored in clear text, even when the flag is not passed.
    /// </summary>
    Task SetAsync<T>(string key, T value, Guid? facilityId = null, bool secret = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a person's edit as <see cref="SetAsync{T}(string, T, Guid?, bool, CancellationToken)"/> does, unless someone
    /// else changed the value since the person read it at <paramref name="expectedVersion"/> (its
    /// <see cref="SystemSetting.Version"/>): then nothing is saved and a <see cref="DbUpdateConcurrencyException"/> (409) is
    /// thrown, so the last writer does not silently win (REL-04). No expected version means the person saw no saved value:
    /// the edit is refused the same way if one was saved meanwhile.
    /// </summary>
    /// <exception cref="DbUpdateConcurrencyException">The value changed, was removed, or was saved, since it was read.</exception>
    Task SetAsync<T>(string key, T value, Guid? facilityId, bool secret, uint? expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>Removes the value of <paramref name="key"/> for the facility (or the global one). False when there was none.</summary>
    Task<bool> RemoveAsync(string key, Guid? facilityId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The change tokens cached setting values depend on: one per setting key, which every cached value of the key expires
/// with when the key is saved, and one for every key. Readers who miss the cache at the same moment all take the same
/// token: the memory cache's GetOrCreate is not atomic, so tokens kept in it could be replaced by a second reader, and a
/// value cached with the replaced token outlived the next change by up to a minute. Another server's change to a key
/// expires it here too (<see cref="IClusterCache"/>), and starting to hear the other servers again expires every key.
/// </summary>
internal sealed class SettingChangeTokens : IClusterCache
{
    public const string SignalTopic = "setting";

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _sources = new(StringComparer.Ordinal);
    private CancellationTokenSource _any = new();

    public string Topic => SignalTopic;

    /// <summary>Expires with the next change to <paramref name="key"/>, or to every key.</summary>
    public IChangeToken For(string key) => new CompositeChangeToken(
    [
        new CancellationChangeToken(_sources.GetOrAdd(key, _ => new CancellationTokenSource()).Token),
        new CancellationChangeToken(Volatile.Read(ref _any).Token),
    ]);

    /// <summary>Expires every cached value of the key. The source is not disposed: a reader may still be taking its token.</summary>
    public void Changed(string key)
    {
        if (_sources.TryRemove(key, out var source))
        {
            source.Cancel();
        }
    }

    /// <summary>Expires every cached value of every key.</summary>
    public void ChangedAll() => Interlocked.Exchange(ref _any, new CancellationTokenSource()).Cancel();

    public void Expire(string? argument)
    {
        if (argument is null)
        {
            ChangedAll();
        }
        else
        {
            Changed(argument);
        }
    }
}

/// <summary>The versions of stored values, for an edit to send back with its change (REL-04).</summary>
public static class SettingVersions
{
    /// <summary>
    /// The version of the value saved for <paramref name="key"/> and exactly <paramref name="facilityId"/> (null: the
    /// hospital-wide value), or null when none is saved: an edit then sends none.
    /// </summary>
    public static Task<uint?> OfAsync(HospitalDbContext db, string key, Guid? facilityId, CancellationToken ct) =>
        db.Set<SystemSetting>().AsNoTracking().Where(s => s.Key == key && s.FacilityId == facilityId).Select(s => (uint?)s.Version).FirstOrDefaultAsync(ct);
}

/// <summary>
/// Values are cached for a minute per key and facility. Every cached value of a key (the hospital-wide one and each
/// facility's merged one) depends on one change token (<see cref="SettingChangeTokens"/>), so saving the key,
/// hospital-wide or for a facility, takes effect at once for every facility on this server. Other servers on the database
/// hear of it through <see cref="IClusterSignals"/> and expire it at once too (SCAL-01); while a server cannot hear them,
/// it reads every value from the database.
/// </summary>
internal sealed class SettingsService(
    HospitalDbContext db, IFieldProtector protector, IMemoryCache cache, SettingChangeTokens changes, IClusterSignals signals, IAuditLogger audit)
    : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);

    // Keys changed in a transaction that has not committed yet: read from the database meanwhile, not cached.
    private HashSet<string>? _uncommitted;

    public async Task<T?> GetAsync<T>(string key, Guid? facilityId = null, CancellationToken cancellationToken = default)
    {
        var json = signals.IsListening && _uncommitted?.Contains(key) != true
            ? await cache.GetOrCreateAsync($"setting:{key}:{facilityId}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheDuration;

                // Taken before the read: a change saved while the value is being read, here or on another server, expires it
                // at once.
                entry.AddExpirationToken(changes.For(key));
                return await ReadAsync(key, facilityId, cancellationToken);
            })
            : await ReadAsync(key, facilityId, cancellationToken);

        return json is null ? default : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private async Task<string?> ReadAsync(string key, Guid? facilityId, CancellationToken cancellationToken)
    {
        var rows = await db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key == key && (s.FacilityId == null || s.FacilityId == facilityId))
            .ToListAsync(cancellationToken);
        var row = rows.OrderByDescending(s => s.FacilityId != null).FirstOrDefault();
        if (row is null)
        {
            return null;
        }

        return row.IsSecret ? SecretSettingValues.Unprotect(protector, row.Value) : row.Value;
    }

    public Task SetAsync<T>(string key, T value, Guid? facilityId = null, bool secret = false, CancellationToken cancellationToken = default) =>
        SaveAsync(key, value, facilityId, secret, checkVersion: false, expectedVersion: null, cancellationToken);

    public Task SetAsync<T>(string key, T value, Guid? facilityId, bool secret, uint? expectedVersion, CancellationToken cancellationToken = default) =>
        SaveAsync(key, value, facilityId, secret, checkVersion: true, expectedVersion, cancellationToken);

    private async Task SaveAsync<T>(
        string key, T value, Guid? facilityId, bool secret, bool checkVersion, uint? expectedVersion, CancellationToken cancellationToken)
    {
        // The flag alone is not trusted: a script, an older admin screen or a module that forgets it would otherwise leave
        // credentials in clear text in the database and in every backup.
        secret |= SecretSettingKeys.IsSecret(key);
        var json = JsonSerializer.Serialize(value, JsonOptions);
        var stored = secret ? SecretSettingValues.Protect(protector, json) : json;

        var row = await db.Set<SystemSetting>().FirstOrDefaultAsync(s => s.Key == key && s.FacilityId == facilityId, cancellationToken);
        if (checkVersion)
        {
            if (row is null && expectedVersion is not null)
            {
                throw new DbUpdateConcurrencyException($"Setting {key} was removed after it was read.");
            }

            if (row is not null)
            {
                db.SetExpectedVersion(row, expectedVersion);
            }
        }

        if (row is null)
        {
            db.Add(new SystemSetting { Key = key, FacilityId = facilityId, Value = stored, IsSecret = secret });
        }
        else
        {
            row.Value = stored;
            row.IsSecret = secret;
        }

        await db.SaveChangesAsync(cancellationToken);
        Changed(key);
    }

    public async Task<bool> RemoveAsync(string key, Guid? facilityId, CancellationToken cancellationToken = default)
    {
        var removed = await DeleteAsync(key, facilityId, cancellationToken);
        Changed(key);
        return removed;
    }

    /// <summary>
    /// Deletes the row outright, not softly: one row per key and facility, and the value may be saved again later. A
    /// delete in SQL bypasses the data audit, so the event it would have written (<c>SystemSetting.delete</c>, every value
    /// the row had) is written here, in the transaction that deletes the row.
    /// </summary>
    private async Task<bool> DeleteAsync(string key, Guid? facilityId, CancellationToken ct)
    {
        var row = await db.Set<SystemSetting>().FirstOrDefaultAsync(s => s.Key == key && s.FacilityId == facilityId, ct);
        if (row is null)
        {
            return false;
        }

        var entry = db.Entry(row);
        var values = UnitOfWorkInterceptor.AuditChanges(entry, "delete");
        entry.State = EntityState.Detached;

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (await db.Set<SystemSetting>().Where(s => s.Id == row.Id).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, $"{nameof(SystemSetting)}.delete")
        {
            EntityType = nameof(SystemSetting),
            EntityId = row.Id.ToString(),
            Details = values,
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return true;
    }

    /// <summary>
    /// Expires every cached value of the key, here and on every other server on the database, once the change is
    /// committed (a setting saved in a caller's transaction too). Expired before, a reader here or on another server could
    /// read the old value meanwhile and cache it for a minute, with nothing left to expire it.
    /// </summary>
    private void Changed(string key)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            (_uncommitted ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
        }

        db.AfterCommit(() =>
        {
            _uncommitted?.Remove(key);
            changes.Changed(key);
            signals.Publish(SettingChangeTokens.SignalTopic, key);
        });
    }
}

/// <param name="Version">The row's version, to send back with a change (<see cref="SaveSettingRequest.Version"/>).</param>
/// <param name="Pending">A change to it waiting for a second administrator (<see cref="SettingGuard"/>), if any.</param>
public sealed record SettingDto(
    Guid Id, string Key, Guid? FacilityId, JsonNode? Value, bool IsSecret, bool HasValue, string? Description, DateTimeOffset? UpdatedAt, uint Version,
    PendingSettingChange? Pending = null);

/// <param name="Version">
/// The version of the value the change was made to (<see cref="SettingDto.Version"/>): 409 when it has changed since.
/// Omit it for a value that was not set when it was read.
/// </param>
/// <param name="Reason">
/// Why, for the administrator who decides a change that waits (<see cref="SettingGuard"/>): required then (400 on
/// <c>reason</c> without it), not kept for a change made at once.
/// </param>
public sealed record SaveSettingRequest(JsonNode? Value, Guid? FacilityId, bool Secret, string? Description, uint? Version = null, string? Reason = null);

/// <summary>
/// What any setting may hold: a value of at most <see cref="MaxValueLength"/> characters of JSON (every server reads the
/// settings into memory), and a description that fits its column. A setting with rules of its own is checked against
/// them by its key when it is saved.
/// </summary>
public sealed class SaveSettingRequestValidator : AbstractValidator<SaveSettingRequest>
{
    public const int MaxValueLength = 64 * 1024;

    public SaveSettingRequestValidator()
    {
        RuleFor(r => r.Value).Must(value => value is null || value.ToJsonString().Length <= MaxValueLength)
            .WithMessage($"A setting holds at most {MaxValueLength / 1024} KB.");
        RuleFor(r => r.FacilityId).OptionalId();
        RuleFor(r => r.Description).SafeText(300);
        RuleFor(r => r.Reason).SafeText(500);
    }
}

internal static class SettingsEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        // Any signed-in user may read non-secret "ui.*" (branding) and "features.*" (feature flags) settings. Every switch
        // in the feature catalogue is given as the server enforces it for the user's facility (default and fallbacks
        // applied), so the apps hide exactly what the server refuses.
        app.MapGet("/api/v1/settings/public", async (HospitalDbContext db, ICurrentUser user, IFeatureFlags features, CancellationToken ct) =>
            {
                var rows = await db.Set<SystemSetting>().AsNoTracking()
                    .Where(s => !s.IsSecret && (s.Key.StartsWith("ui.") || s.Key.StartsWith("features."))
                                && (s.FacilityId == null || s.FacilityId == user.FacilityId))
                    .ToListAsync(ct);
                var merged = rows.OrderBy(r => r.FacilityId != null)
                    .GroupBy(r => r.Key)
                    .ToDictionary(g => g.Key, g => JsonNode.Parse(g.Last().Value));
                foreach (var feature in FeatureCatalog.All)
                {
                    merged[feature.Key] = JsonValue.Create(await features.IsEnabledAsync(feature.Key, user.FacilityId, ct));
                }

                return TypedResults.Ok(merged);
            })
            .WithTags("Settings")
            .RequireAuthorization();

        var admin = app.MapGroup("/api/v1/admin/settings").WithTags("Administration").RequirePermission(PlatformPermissions.SettingsManage);

        admin.MapGet("/", async (string? prefix, HospitalDbContext db, SettingChanges changes, CancellationToken ct) =>
        {
            var query = db.Set<SystemSetting>().AsNoTracking();
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                query = query.Where(s => s.Key.StartsWith(prefix));
            }

            var rows = await query.OrderBy(s => s.Key).ToListAsync(ct);
            var pending = await changes.PendingAsync(ct);

            // A secret key saved in clear text before encryption was enforced is still never shown.
            return TypedResults.Ok(rows.Select(s => (Row: s, Secret: s.IsSecret || SecretSettingKeys.IsSecret(s.Key))).Select(x => new SettingDto(
                x.Row.Id, x.Row.Key, x.Row.FacilityId, x.Secret ? null : JsonNode.Parse(x.Row.Value), x.Secret, x.Row.Value != "null", x.Row.Description,
                x.Row.UpdatedAt ?? x.Row.CreatedAt, x.Row.Version, pending.GetValueOrDefault(SettingGuard.SubjectId(x.Row.Key, x.Row.FacilityId)))));
        });

        // What a save would do, before it is made: the settings screens ask for a reason only when the change will wait.
        admin.MapPost("/{key}/check", async (
            string key, SaveSettingRequest request, SettingChanges changes, IOptions<PlatformOptions> platform, CancellationToken ct) =>
        {
            if (Refusal(key, request, platform.Value) is { } refused)
            {
                return refused;
            }

            var change = await changes.JudgeAsync(key, request, ct);
            return TypedResults.Ok(new SettingChangeCheck(change.Waits, change.Name, change.Rule?.Controls, change.From, change.To));
        }).WithValidation<SaveSettingRequest>();

        admin.MapPut("/{key}", async (
            string key, SaveSettingRequest request, ISettingsService settings, SettingChanges changes, IAuditLogger audit, HospitalDbContext db,
            FeatureSwitches features, IOptions<PlatformOptions> platform, CancellationToken ct) =>
        {
            if (Refusal(key, request, platform.Value) is { } refused)
            {
                return refused;
            }

            // A feature switch, here usually a branch's own, keeps what every switch needs as on the Features screen. The check
            // and the save are one transaction, under the switches' lock. A switch never waits for a second administrator.
            await using var switchChange = FeatureCatalog.Find(key) is not null && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
            if (await features.SettingRefusalAsync(key, request.Value, request.FacilityId, ct) is { } needs)
            {
                return needs.ToProblem();
            }

            // A change that loosens a guarded setting, or changes where money, patients' data or alerts go, waits for a
            // second administrator (SettingGuard); the stricter direction, and any other setting, is saved at once.
            var change = await changes.JudgeAsync(key, request, ct);
            if (change.Waits)
            {
                if (string.IsNullOrWhiteSpace(request.Reason))
                {
                    return Error.Field("reason", $"{change.Summary} waits for a second administrator. Say why, for the one who decides it.").ToProblem();
                }

                return (await changes.AskAsync(key, request, change, ct))
                    .ToHttpResult(asked => TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked));
            }

            // SetAsync encrypts *.secret keys even when the request leaves "secret" unset.
            var secret = request.Secret || SecretSettingKeys.IsSecret(key);
            await settings.SetAsync(key, request.Value, request.FacilityId, secret, request.Version, ct);
            if (request.Description is not null)
            {
                await db.Set<SystemSetting>().Where(s => s.Key == key && s.FacilityId == request.FacilityId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, request.Description), ct);
            }

            await audit.WriteAsync(new AuditEntry(AuditCategories.Admin, SettingChanges.ChangedAction, change.Guarded ? change.Summary : $"Changed setting {key}")
            {
                EntityType = nameof(SystemSetting),
                EntityId = key,
                Details = secret ? new { secret = true } : request.Value,
                Severity = change.Guarded || key.StartsWith("integrations.", StringComparison.Ordinal) || secret ? AuditSeverity.Warning : AuditSeverity.Info,
            }, ct);
            if (switchChange is not null)
            {
                await switchChange.CommitAsync(ct);
            }

            return TypedResults.NoContent();
        }).WithValidation<SaveSettingRequest>().FirstSaveCreates();
    }

    /// <summary>Why <paramref name="request"/> cannot be saved as <paramref name="key"/> at all, or null.</summary>
    private static IResult? Refusal(string key, SaveSettingRequest request, PlatformOptions platform)
    {
        if (key.Length is 0 or > 128 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            return Error.Field("key", "Use letters, digits, dots, dashes or underscores.").ToProblem();
        }

        if ((TrainingDatabase.Problem(key) ?? AuditRetention.SettingProblem(key) ?? OutboxHolds.SettingProblem(key) ?? PrintTemplateCatalog.SettingProblem(key)
             ?? Files.OneDrive.PersonalOneDrive.SettingProblem(key)) is { } serverSet)
        {
            return Error.Field("key", serverSet).ToProblem();
        }

        // A setting with rules of its own is refused here, not read leniently later (a default, or the nearest value allowed).
        return (AntiAutomationSettings.Problem(key, request.Value)
                ?? AdministrationOnDesktop.Problem(key, request.Value, request.FacilityId)
                ?? TrainingSimulators.Problem(key, request.Value, platform)
                ?? Jobs.BackupOffsite.Problem(key, request.Value, request.FacilityId)
                ?? LocalAiServer.Problem(key, request.Value)) is { } problem
            ? Error.Field("value", problem).ToProblem()
            : null;
    }
}
