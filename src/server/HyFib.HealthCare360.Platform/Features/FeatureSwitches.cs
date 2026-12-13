using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Features;

/// <summary>A switch as it stands hospital-wide.</summary>
/// <param name="Version">The saved hospital-wide value's version; null while the switch is at its default.</param>
public sealed record FeatureState(FeatureDefinition Feature, bool Enabled, uint? Version);

/// <summary>A branch whose own switch keeps a feature off there (a <c>false</c> saved for the facility).</summary>
public sealed record FeatureOffAtBranch(Guid FacilityId, string Branch, FeatureDefinition Feature);

/// <summary>Every switch as the database holds it: the hospital-wide values, and the branches' own <c>false</c>.</summary>
public sealed class FeatureBoard
{
    internal FeatureBoard(IReadOnlyList<FeatureState> switches, IReadOnlyList<FeatureOffAtBranch> offAtBranches)
    {
        Switches = switches;
        OffAtBranches = offAtBranches;
        On = switches.Where(s => s.Enabled).Select(s => s.Feature.Key).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Each switch of the catalogue, in its order.</summary>
    public IReadOnlyList<FeatureState> Switches { get; }

    /// <summary>The features a branch has turned off for itself.</summary>
    public IReadOnlyList<FeatureOffAtBranch> OffAtBranches { get; }

    /// <summary>The keys of the switches that are on hospital-wide.</summary>
    public IReadOnlySet<string> On { get; }

    /// <summary>The checksum of the switches on hospital-wide, as a rollout profile's (<see cref="RolloutProfile.ChecksumOf"/>).</summary>
    public string Checksum => RolloutProfile.ChecksumOf(Switches.Where(s => s.Enabled).Select(s => s.Feature.Code));

    /// <summary>The branches that have a switch of their own, by id, with their names.</summary>
    internal IReadOnlyDictionary<Guid, string> Branches => OffAtBranches.GroupBy(o => o.FacilityId).ToDictionary(g => g.Key, g => g.First().Branch);

    /// <summary>The keys of the switches on at a branch, were the hospital-wide ones <paramref name="on"/>.</summary>
    internal IReadOnlySet<string> OnAt(Guid facilityId, IReadOnlySet<string> on) =>
        on.Except(OffAtBranches.Where(o => o.FacilityId == facilityId).Select(o => o.Feature.Key), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
}

/// <summary>What applying a rollout profile changes (or would change, for a dry run).</summary>
/// <param name="TurnedOn">The switches turned on, in the catalogue's order.</param>
/// <param name="TurnedOff">The switches turned off, in the catalogue's order.</param>
/// <param name="Checksum">The checksum of what is on afterwards, which is the profile's.</param>
public sealed record FeatureProfileChanges(IReadOnlyList<FeatureDefinition> TurnedOn, IReadOnlyList<FeatureDefinition> TurnedOff, string Checksum)
{
    /// <summary>The setting keys changed.</summary>
    public IEnumerable<string> Keys => TurnedOn.Concat(TurnedOff).Select(f => f.Key);
}

/// <summary>
/// Changes the feature switches the way every way of changing them must: the Features screen, the settings store for a
/// branch, and a rollout profile applied on the server (<c>features apply</c>). Each change keeps every switch's needs
/// (<see cref="FeatureRules"/>), hospital-wide and at every branch with a switch of its own, and is audited as
/// <c>feature.changed</c> in the transaction that saves it. Changes take turns under one lock, so two administrators
/// cannot each turn off what the other's change needs.
/// </summary>
public sealed class FeatureSwitches(HospitalDbContext db, ISettingsService settings, IAuditLogger audit)
{
    public const string ChangedAction = "feature.changed";

    /// <summary>Every switch, read from the database (not the settings cache), as it stands now.</summary>
    public async Task<FeatureBoard> ReadAsync(CancellationToken ct)
    {
        var rows = await db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key.StartsWith(FeatureKeys.Prefix) && !s.IsSecret)
            .Select(s => new { s.Key, s.FacilityId, s.Value, s.Version })
            .ToListAsync(ct);
        var hospitalWide = rows.Where(r => r.FacilityId == null).ToDictionary(r => r.Key, StringComparer.Ordinal);
        var switches = FeatureCatalog.All
            .Select(feature => hospitalWide.TryGetValue(feature.Key, out var row)
                ? new FeatureState(feature, SwitchOf(row.Value) ?? feature.DefaultEnabled, row.Version)
                : new FeatureState(feature, feature.DefaultEnabled, null))
            .ToList();

        var offRows = rows.Where(r => r.FacilityId != null && FeatureCatalog.Find(r.Key) is not null && SwitchOf(r.Value) == false).ToList();
        var facilityIds = offRows.Select(r => r.FacilityId!.Value).Distinct().ToList();
        var names = facilityIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters()
                .Where(f => facilityIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        var offAtBranches = offRows
            .Select(r => new FeatureOffAtBranch(r.FacilityId!.Value, names.GetValueOrDefault(r.FacilityId.Value, r.FacilityId.Value.ToString()), FeatureCatalog.Get(r.Key)))
            .OrderBy(o => o.Branch, StringComparer.Ordinal).ThenBy(o => IndexOf(o.Feature))
            .ToList();
        return new FeatureBoard(switches, offAtBranches);
    }

    /// <summary>
    /// Turns a switch on or off hospital-wide, as the Features screen does, unless that breaks what a switch needs here or
    /// at a branch: 422 <see cref="FeatureRules.NeedsCode"/> or <see cref="FeatureRules.NeededCode"/>, naming what to
    /// change first. <paramref name="version"/> is the version the switch was shown at: 409 when it has changed since (REL-04).
    /// </summary>
    public async Task<Result<FeatureState>> SetAsync(FeatureDefinition feature, bool enabled, uint? version, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(ct);
        var board = await ReadAsync(ct);
        var wasEnabled = board.On.Contains(feature.Key);
        if (wasEnabled != enabled && Refusal(board, feature, enabled) is { } refused)
        {
            return refused;
        }

        audit.Add(Changed(feature, enabled, wasEnabled, actor: null, details: null));
        await settings.SetAsync(feature.Key, enabled, facilityId: null, secret: false, version, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return new FeatureState(feature, enabled, await SettingVersions.OfAsync(db, feature.Key, null, ct));
    }

    /// <summary>
    /// Why the settings store cannot save <paramref name="value"/> as the switch <paramref name="key"/>, hospital-wide
    /// (<paramref name="facilityId"/> null) or for one branch; null when it can, or when the key is not a switch. A value
    /// that is not <c>true</c> or <c>false</c> leaves the hospital-wide switch (<see cref="FeatureFlags"/>), and a branch's
    /// <c>true</c> follows it too. Call it in the transaction that saves the value.
    /// </summary>
    public async Task<Error?> SettingRefusalAsync(string key, JsonNode? value, Guid? facilityId, CancellationToken ct)
    {
        if (FeatureCatalog.Find(key) is not { } feature)
        {
            return null;
        }

        await LockAsync(ct);
        var board = await ReadAsync(ct);
        var saved = value is null ? null : SwitchOf(value.ToJsonString());
        if (facilityId is not { } branch)
        {
            var enabled = saved ?? feature.DefaultEnabled;
            return board.On.Contains(feature.Key) == enabled ? null : Refusal(board, feature, enabled);
        }

        var before = board.OnAt(branch, board.On);
        var after = board.On.Contains(feature.Key) && saved != false;
        if (before.Contains(feature.Key) == after)
        {
            return null;
        }

        var name = board.Branches.GetValueOrDefault(branch)
                   ?? await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().Where(f => f.Id == branch).Select(f => f.Name).FirstOrDefaultAsync(ct)
                   ?? branch.ToString();
        return FeatureRules.Refusal(feature, after, before, name);
    }

    /// <summary>
    /// Sets every hospital-wide switch to match <paramref name="profile"/>: what it lists on, everything else off. Refused
    /// as a whole, with nothing changed, when a branch's own switch would leave something there without what it needs.
    /// Each switch changed is audited as on the Features screen, naming the profile and <paramref name="actor"/> (the
    /// signed-in user when null). <paramref name="dryRun"/> says what would change and changes nothing.
    /// </summary>
    public async Task<Result<FeatureProfileChanges>> ApplyAsync(RolloutProfile profile, bool dryRun, string? actor, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(ct);
        var board = await ReadAsync(ct);
        var target = profile.OnKeys;
        var problems = FeatureRules.Problems(target).Select(p => p.Message)
            .Concat(board.Branches.SelectMany(branch => FeatureRules.Problems(board.OnAt(branch.Key, target))
                .Select(p => $"At {branch.Value}, {p.Message} The branch has turned {FeatureRules.Names(p.Missing)} off for itself: change its own switch first.")))
            .ToList();
        if (problems.Count > 0)
        {
            return Error.Rule(FeatureRules.NeedsCode, string.Join('\n', problems));
        }

        var turnedOn = board.Switches.Where(s => !s.Enabled && target.Contains(s.Feature.Key)).Select(s => s.Feature).ToList();
        var turnedOff = board.Switches.Where(s => s.Enabled && !target.Contains(s.Feature.Key)).Select(s => s.Feature).ToList();
        var changes = new FeatureProfileChanges(turnedOn, turnedOff, profile.Checksum);
        if (dryRun)
        {
            return changes;
        }

        var details = new { site = profile.Site, wave = profile.Wave, checksum = profile.Checksum };
        foreach (var feature in FeatureCatalog.All.Where(f => turnedOn.Contains(f) || turnedOff.Contains(f)))
        {
            var enabled = turnedOn.Contains(feature);
            audit.Add(Changed(feature, enabled, wasEnabled: !enabled, actor, details));
            await settings.SetAsync(feature.Key, enabled, facilityId: null, secret: false, ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return changes;
    }

    /// <summary>
    /// Tells every HC360 server on the database that these switches changed, so each reads them again at once rather than
    /// within the minute its settings cache keeps them. A change made through a server is told by that server; this is for
    /// a change made where none runs, such as <c>features apply</c> on the Server Node's console.
    /// </summary>
    public Task SignalServersAsync(IEnumerable<string> keys, CancellationToken ct)
    {
        var payloads = keys.Select(key => $"{SettingChangeTokens.SignalTopic}:{key}").ToArray();
        return payloads.Length == 0
            ? Task.CompletedTask
            : db.Database.ExecuteSqlAsync($"SELECT pg_notify({ClusterSignals.Channel}, p) FROM unnest({payloads}) AS p", ct);
    }

    /// <summary>Why changing <paramref name="feature"/> hospital-wide breaks a need here or at a branch, or null.</summary>
    private static Error? Refusal(FeatureBoard board, FeatureDefinition feature, bool enabled)
    {
        if (FeatureRules.Refusal(feature, enabled, board.On) is { } here)
        {
            return here;
        }

        // A branch follows the hospital-wide switch unless it has turned the feature off for itself.
        foreach (var (branch, name) in board.Branches.OrderBy(b => b.Value, StringComparer.Ordinal))
        {
            var onThere = board.OnAt(branch, board.On);
            var after = enabled && !board.OffAtBranches.Any(o => o.FacilityId == branch && o.Feature == feature);
            if (onThere.Contains(feature.Key) != after && FeatureRules.Refusal(feature, after, onThere, name) is { } there)
            {
                return there;
            }
        }

        return null;
    }

    private static AuditEntry Changed(FeatureDefinition feature, bool enabled, bool wasEnabled, string? actor, object? details) =>
        new(AuditCategories.Admin, ChangedAction, $"{feature.Name}: turned {(enabled ? "on" : "off")}")
        {
            EntityType = "Feature",
            EntityId = feature.Key,
            Details = details is null ? new { feature = feature.Code, enabled, wasEnabled } : new { feature = feature.Code, enabled, wasEnabled, profile = details },
            Severity = enabled ? AuditSeverity.Info : AuditSeverity.Warning,
            UserName = actor,
        };

    /// <summary>Changes to the switches take turns, on every server node, until their transaction ends.</summary>
    private Task LockAsync(CancellationToken ct) =>
        db.Database.CurrentTransaction is null
            ? throw new InvalidOperationException("Change a feature switch inside the transaction that saves it: the lock lasts as long as that transaction.")
            : db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"features"}, 0))", ct);

    private static bool? SwitchOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return FeatureFlags.Switch(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int IndexOf(FeatureDefinition feature) => FeatureCatalog.All.ToList().IndexOf(feature);
}
