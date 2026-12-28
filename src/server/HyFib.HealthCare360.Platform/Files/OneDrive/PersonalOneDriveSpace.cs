using System.Globalization;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The storage of a personal account's OneDrive, in bytes, as Microsoft Graph gives it: all of the account's, which its
/// other files and its Outlook.com mail use too.
/// </summary>
internal sealed record OneDriveSpace(long Total, long Remaining);

/// <summary>What HC360's documents take, in bytes: those copied, those whose copy waits, and those saved in the last week.</summary>
internal sealed record DocumentSizes(long Copied, long Waiting, long LastWeek);

/// <summary>
/// One look at the personal OneDrive's storage: what Microsoft said (<paramref name="Space"/>), or why it did not
/// (<paramref name="Unknown"/>), and what HC360's documents took then.
/// </summary>
internal sealed record OneDriveSpaceLook(OneDriveSpace? Space, string? Unknown, DocumentSizes Sizes);

/// <summary>
/// Says, before a personal account's OneDrive is full, that it fills: a free account holds 5 GB. Nothing is lost when it is
/// full (a document is saved on this server, and its copy waits), but what waits is on this server alone, so the account
/// needs more storage in time. HC360 copies what waits by itself once there is room, with nothing to connect again.
/// </summary>
internal static class PersonalOneDriveSpace
{
    /// <summary>How often the storage is looked at.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(15);

    /// <summary>At the last week's rate, how many days before it is full it is said, and said as critical.</summary>
    public const int WarnDays = 30;

    public const int CriticalDays = 7;

    private const long Megabyte = 1024 * 1024;
    private const long Gigabyte = 1024 * Megabyte;

    private const string WhatToDo =
        "Give the account more storage, or free space in it: HC360 then copies what waits by itself, with nothing to connect again. " +
        "Until then saving goes on, and a document without a copy is on this server alone.";

    /// <summary>
    /// What to say of the storage; null while there is room enough, and before the first look. That it cannot be seen is not
    /// said while copies fail (<paramref name="failing"/>): why they do says it.
    /// </summary>
    public static HealthWarning? Warning(OneDriveSpaceLook? look, DocumentCopyHealth.Failing? failing = null)
    {
        if (look is null)
        {
            return null;
        }

        if (look.Space is not { } space)
        {
            return failing is not null ? null : new HealthWarning(DocumentCopyWarnings.SpaceUnknownCode, "warning",
                $"HC360 cannot see how much space is left in the personal OneDrive ({look.Unknown}), so it cannot say in time that it fills. " +
                $"HC360's copies take about {Size(look.Sizes.Copied)}: look at the account's storage at onedrive.com now and then.");
        }

        if (space.Remaining <= 0)
        {
            return Say("critical", $"The personal OneDrive is full: its {Size(space.Total)} are used.");
        }

        if (look.Sizes.Waiting > space.Remaining)
        {
            return Say("critical", $"The documents not copied yet need about {Size(look.Sizes.Waiting)}, and the personal OneDrive has {Size(space.Remaining)} of its {Size(space.Total)} left.");
        }

        // The rate decides, where there is one. Without one, a share of the storage does, no more than 5 GB (critical: 1 GB):
        // a tenth of a large OneDrive is years of documents.
        var days = DaysLeft(space, look.Sizes);
        var critical = days <= CriticalDays || space.Remaining <= Math.Min(space.Total / 20, Gigabyte);
        if (!critical && !(days <= WarnDays) && space.Remaining > Math.Min(space.Total / 5, 5 * Gigabyte))
        {
            return null;
        }

        var lasts = days is { } left and <= 365 ? $", enough for about {left} {(left == 1 ? "day" : "days")} at the last week's rate" : string.Empty;
        return Say(critical ? "critical" : "warning", $"The personal OneDrive has {Size(space.Remaining)} of its {Size(space.Total)} left{lasts}.");
    }

    /// <summary>The whole days until it is full, at the rate documents were saved in the last week; null when none were.</summary>
    internal static long? DaysLeft(OneDriveSpace space, DocumentSizes sizes) =>
        sizes.LastWeek <= 0 ? null : (long)((space.Remaining - sizes.Waiting) / (sizes.LastWeek / 7d));

    internal static string Size(long bytes) => bytes >= Gigabyte
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)Gigabyte:0.0} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, bytes) / (double)Megabyte:0} MB");

    private static HealthWarning Say(string severity, string what) => new(DocumentCopyWarnings.SpaceLowCode, severity, $"{what} {WhatToDo}");
}
