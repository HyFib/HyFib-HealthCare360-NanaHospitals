using System.Globalization;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>Hospital-local (IST) date helpers for the Tasks module.</summary>
public static class TasksClock
{
    private static readonly TimeSpan Ist = TimeSpan.FromMinutes(330);

    /// <summary>The UTC instant at which the local <paramref name="date"/> starts (IST has no daylight saving).</summary>
    public static DateTimeOffset StartOfDayUtc(DateOnly date) => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), Ist).ToUniversalTime();

    public static DateOnly LocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(Ist).DateTime);
}

/// <summary>
/// Facility settings for task timing (TSK-05), per facility or global; read leniently and clamped. The service level of a
/// kind of task is <c>tasks.sla.{type}</c> in minutes (for example <c>tasks.sla.opd.vitals</c>), defaulting to the
/// catalogue's; the minutes a task may stay overdue before the administrator is told is <c>tasks.escalation.level2Minutes</c>.
/// </summary>
public sealed class TaskSettings(ISettingsService settings)
{
    public const string SlaKeyPrefix = "tasks.sla.";
    public const string RoleKeyPrefix = "tasks.queue.";
    public const string Level2Key = "tasks.escalation.level2Minutes";
    public const int MaxMinutes = 7 * 24 * 60;

    public static string SlaKey(string typeCode) => SlaKeyPrefix + typeCode;

    public static string QueueKey(string typeCode) => RoleKeyPrefix + typeCode;

    /// <summary>
    /// The role whose queue receives this kind of task: <c>tasks.queue.{type}</c> when the hospital has named one (its own
    /// role for the billing counter, say), else the catalogue's.
    /// </summary>
    public async Task<string?> QueueRoleAsync(string typeCode, Guid? facilityId, CancellationToken ct)
    {
        JsonElement? element;
        try
        {
            element = await settings.GetAsync<JsonElement?>(QueueKey(typeCode), facilityId, ct);
        }
        catch (JsonException)
        {
            element = null;
        }

        return element is { ValueKind: JsonValueKind.String } text && !string.IsNullOrWhiteSpace(text.GetString())
            ? text.GetString()!.Trim()
            : TaskTypes.Find(typeCode)?.DefaultRole;
    }

    /// <summary>The minutes a task of this kind may take; 0 means it has no due time of its own.</summary>
    public async Task<int> SlaMinutesAsync(string typeCode, Guid? facilityId, CancellationToken ct) =>
        Math.Clamp(await ReadIntAsync(SlaKey(typeCode), facilityId, TaskTypes.Find(typeCode)?.DefaultSlaMinutes ?? 0, ct), 0, MaxMinutes);

    public async Task<int> Level2GraceMinutesAsync(Guid? facilityId, CancellationToken ct) =>
        Math.Clamp(await ReadIntAsync(Level2Key, facilityId, EscalationRules.DefaultLevel2GraceMinutes, ct), 0, MaxMinutes);

    /// <summary>The due time of a task of this kind opened at <paramref name="openedAt"/>; null when the kind has no SLA.</summary>
    public async Task<DateTimeOffset?> DueAtAsync(string typeCode, Guid? facilityId, DateTimeOffset openedAt, CancellationToken ct) =>
        await SlaMinutesAsync(typeCode, facilityId, ct) is > 0 and var minutes ? openedAt.AddMinutes(minutes) : null;

    private async Task<int> ReadIntAsync(string key, Guid? facilityId, int fallback, CancellationToken ct)
    {
        JsonElement? element;
        try
        {
            element = await settings.GetAsync<JsonElement?>(key, facilityId, ct);
        }
        catch (JsonException)
        {
            return fallback;
        }

        return element switch
        {
            { ValueKind: JsonValueKind.Number } number when number.TryGetInt32(out var value) => value,
            { ValueKind: JsonValueKind.String } text when int.TryParse(text.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => fallback,
        };
    }
}
