using System.Globalization;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>What HC360's documents take, in bytes: every one of them, and those saved in the last week.</summary>
internal sealed record DocumentSizes(long All, long LastWeek);

/// <summary>
/// Says, before the OneDrive account is full, that it fills: a free account holds 5 GB. HC360 cannot see the account, so it
/// counts its own documents against the storage it was told (<see cref="DocumentCopyOptions.SyncedStorageGb"/>). Nothing is
/// lost when it is full: a document is saved on this server and its copy waits in the folder, which the OneDrive app uploads
/// by itself once there is room.
/// </summary>
internal static class SyncedFolderStorage
{
    /// <summary>How often the documents are added up.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(15);

    /// <summary>At the last week's rate, how many days before it is full it is said, and said as critical.</summary>
    public const int WarnDays = 30;

    public const int CriticalDays = 7;

    private const long Megabyte = 1024 * 1024;
    private const long Gigabyte = 1024 * Megabyte;

    /// <summary>What to say; null while there is room enough, before the documents were added up, and when no storage was given.</summary>
    public static HealthWarning? Warning(DocumentSizes? sizes, double storageGb)
    {
        if (sizes is null || storageGb <= 0)
        {
            return null;
        }

        var total = (long)(storageGb * Gigabyte);
        var left = total - sizes.All;
        if (left <= 0)
        {
            return Say("critical", $"HC360's documents take {Size(sizes.All)}, and the OneDrive account holds {Size(total)}: it is full.");
        }

        // The rate decides, where there is one. Without one, a share of the storage does, no more than 5 GB (critical: 1 GB):
        // a tenth of a large OneDrive is years of documents.
        var days = DaysLeft(left, sizes.LastWeek);
        var critical = days <= CriticalDays || left <= Math.Min(total / 20, Gigabyte);
        if (!critical && !(days <= WarnDays) && left > Math.Min(total / 5, 5 * Gigabyte))
        {
            return null;
        }

        var lasts = days is { } count and <= 365 ? $", enough for about {count} {(count == 1 ? "day" : "days")} at the last week's rate" : string.Empty;
        return Say(critical ? "critical" : "warning", $"HC360's documents take {Size(sizes.All)} of the OneDrive account's {Size(total)}. {Size(left)} are left{lasts}.");
    }

    /// <summary>The whole days until it is full, at the rate documents were saved in the last week; null when none were.</summary>
    internal static long? DaysLeft(long left, long lastWeek) => lastWeek <= 0 ? null : (long)(left / (lastWeek / 7d));

    internal static string Size(long bytes) => bytes >= Gigabyte
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)Gigabyte:0.0} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, bytes) / (double)Megabyte:0} MB");

    private static HealthWarning Say(string severity, string what) => new(DocumentCopyWarnings.StorageLowCode, severity,
        $"{what} This is HC360's own count: the account's other files and its Outlook.com mail use the same storage, so it may fill sooner. Give the account more " +
        "storage, then run Enable-HC360DocumentCopy.ps1 -StorageGb with its new size. OneDrive then uploads what waits by itself. Until then saving goes on, and a " +
        "document OneDrive does not hold is on this server alone.");
}
