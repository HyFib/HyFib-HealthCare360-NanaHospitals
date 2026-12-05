using System.Globalization;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Networking;

/// <summary>What the backup history says of the test restores, for System health (<see cref="SystemHealthBackups.RestoreTestWarning"/>).</summary>
/// <param name="LastPassedAt">When the newest test restore that passed was made; null when none has.</param>
/// <param name="LastTestedAt">When the newest test restore was made, whatever its outcome; null when none has been.</param>
/// <param name="LastPassed">Whether that one passed.</param>
/// <param name="LastNote">What it found, or why it failed.</param>
/// <param name="LastFile">The backup it restored.</param>
/// <param name="OldestBackupAt">When the oldest verified full backup in the history was made: a new installation has had no night to test one.</param>
internal sealed record RestoreTestHistory(
    DateTimeOffset? LastPassedAt, DateTimeOffset? LastTestedAt, bool? LastPassed, string? LastNote, string? LastFile, DateTimeOffset? OldestBackupAt);

/// <summary>
/// How the backups are set up and checked, on System health (DED-16, DED-17). Nightly backups switched off leave the
/// hospital's data with no backup at all, and every other backup warning silent: critical, which tells IT on-call
/// (<see cref="SystemHealthAlerts"/>). No second disk or NAS leaves every backup on the server's own disk, lost with the database if that disk fails: critical,
/// as the installer refuses to finish without one unless <c>-NoSecondaryBackup</c> acknowledges the risk.
/// Where two or more disks take turns as the second copy (<see cref="BackupDisk"/>), the disk in place past
/// <see cref="BackupOptions.DiskRotationDays"/> leaves no copy away from the building but the off-site one: a warning.
/// No test restore that passed for <see cref="BackupTestRestoreOptions.WarnAfterDays"/> means nothing shows the backups
/// would restore (<see cref="BackupRestoreTest"/>), and a copy on the second disk that no longer reads back as made is no
/// copy (<see cref="BackupUpkeep"/>): warnings both. Nothing is said on a training or test server
/// (<see cref="PlatformOptions.AllowsSimulators"/>), whose data is not the hospital's.
/// </summary>
internal static class SystemHealthBackups
{
    public const string DisabledCode = "backup.disabled";
    public const string NoSecondCopyCode = "backup.no_second_copy";
    public const string DiskNotSwappedCode = "backup.disk_not_swapped";
    public const string RestoreTestCode = "backup.restore_test";
    public const string CopyDamagedCode = "backup.copy_damaged";

    /// <summary>How far back the copies are read to tell whether disks take turns: two or more disks with copies in it.</summary>
    public static readonly TimeSpan RotationSeenWithin = TimeSpan.FromDays(90);

    public static async Task<IReadOnlyList<HealthWarning>> WarningsAsync(HospitalDbContext db, PlatformOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var backupsDirectory = string.IsNullOrWhiteSpace(options.Backup.Directory)
            ? Path.Combine(DataDirectories.ResolveRoot(options.DataDirectory), "backups")
            : options.Backup.Directory;
        var warnings = new List<HealthWarning>(SetUpWarnings(options.Backup, options.AllowsSimulators, backupsDirectory));
        if (options.AllowsSimulators || !options.Backup.Enabled)
        {
            return warnings;
        }

        var zone = PlatformServiceCollectionExtensions.ResolveTimeZone(options.TimeZone);
        if (RestoreTestWarning(await RestoreTestHistoryAsync(db, ct), options.Backup.TestRestore, now, zone) is { } untested)
        {
            warnings.Add(untested);
        }

        // A synced folder is on the server's own disk: only the cloud check and the lab PC's witness show it left (SRS BKS-02).
        if (options.Backup.SecondaryKind == BackupSecondaryKind.SyncedFolder && warnings.All(w => w.Code != NoSecondCopyCode))
        {
            warnings.AddRange(SystemHealthSyncedBackups.Warnings(options, await SystemHealthSyncedBackups.EvidenceAsync(db, now, ct), now, zone));
        }

        if (options.Backup.SecondaryDirectory is not { Length: > 0 })
        {
            return warnings;
        }

        // Every copy of a backup still kept: the longest a backup is kept, whatever its kind.
        var since = now - TimeSpan.FromDays(options.Backup.RetentionDays);
        var records = await db.Set<BackupRun>().AsNoTracking()
            .Where(r => r.SecondaryCopies != null && r.StartedAt >= since)
            .Select(r => new { r.FileName, r.SecondaryCopies })
            .ToListAsync(ct);
        var copies = records.SelectMany(r => BackupCopies.Read(r.SecondaryCopies).Select(c => (File: r.FileName ?? string.Empty, Copy: c))).ToList();
        if (DiskWarning(copies.Select(c => c.Copy).Where(c => c.CopiedAt >= now - RotationSeenWithin), options.Backup.DiskRotationDays, now, zone) is { } notSwapped)
        {
            warnings.Add(notSwapped);
        }

        if (DamagedCopiesWarning(copies, options.Backup.CopyCheckDays, now) is { } damaged)
        {
            warnings.Add(damaged);
        }

        return warnings;
    }

    /// <summary>
    /// The test restores' warning for <paramref name="history"/> at <paramref name="now"/>, with times in the hospital's
    /// <paramref name="zone"/>: once none has passed for <see cref="BackupTestRestoreOptions.WarnAfterDays"/>, with the
    /// last one's outcome; while none has been tried, only once the oldest backup is that old, so a new installation has
    /// had its nights to try; and while test restores are switched off.
    /// </summary>
    public static HealthWarning? RestoreTestWarning(RestoreTestHistory history, BackupTestRestoreOptions settings, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled)
        {
            return new(RestoreTestCode, "warning",
                "Test restores are switched off (HealthCare360:Backup:TestRestore:Enabled is false in hc360.settings.json): nothing checks that the backups " +
                "would restore until someone restores one by hand. Switch them back on and restart the HC360Server service.");
        }

        var limit = TimeSpan.FromDays(Math.Max(settings.WarnAfterDays, 1));
        if (history.LastPassedAt is { } passed && now - passed <= limit)
        {
            return null;
        }

        if (history.LastTestedAt is not { } tested)
        {
            return history.OldestBackupAt is { } oldest && now - oldest > limit
                ? new(RestoreTestCode, "warning",
                    "No backup has been test-restored yet, so nothing shows the backups would restore. Once a week, during the backups' nightly upkeep " +
                    "(03:30), HC360 restores the newest backup into a scratch database and checks it holds what it should: check that the server that runs " +
                    "the background jobs is up.")
                : null;
        }

        var none = history.LastPassedAt is { } p
            ? $"No backup has passed a test restore since {Local(p, zone)}"
            : "No backup has passed a test restore yet";
        var last = history.LastPassed == false
            ? $"The last test, of {history.LastFile} on {Local(tested, zone)}, failed: {Sentence(history.LastNote)} A test runs again each night until one passes."
            : $"None has been tried since {Local(tested, zone)}: check that the server that runs the background jobs is up.";
        return new(RestoreTestCode, "warning",
            $"{none}, so nothing shows the backups would restore. {last} The deployment guide (section 8, \"Test restores\") says what to do.");
    }

    /// <summary>
    /// The copies on the second disk or NAS whose last read-back, within the last two rounds of checks, found them no longer
    /// matching their backups, and that could not be copied again from the server: a warning naming them. A damaged copy
    /// still on the disk is read back again each round, and stays named; one retention removed is not, and drops out.
    /// </summary>
    public static HealthWarning? DamagedCopiesWarning(IEnumerable<(string File, BackupCopy Copy)> copies, int copyCheckDays, DateTimeOffset now)
    {
        var recent = now - (2 * TimeSpan.FromDays(Math.Max(copyCheckDays, 1)));
        var damaged = copies.Where(c => c.Copy.Problem is not null && c.Copy.CheckedAt >= recent).OrderByDescending(c => c.Copy.CheckedAt).ToList();
        if (damaged.Count == 0)
        {
            return null;
        }

        var named = string.Join(", ", damaged.Take(3).Select(d => d.Copy.Disk is { } disk ? $"{d.File} on disk {disk}" : d.File))
                    + (damaged.Count > 3 ? string.Create(CultureInfo.InvariantCulture, $" and {damaged.Count - 3} more") : string.Empty);
        var copiesOf = damaged.Count == 1 ? "A copy" : string.Create(CultureInfo.InvariantCulture, $"{damaged.Count} copies");
        return new(CopyDamagedCode, "warning",
            $"{copiesOf} on the second disk or NAS no longer read back as made: {named}. {Sentence(damaged[0].Copy.Problem)} Replace the disk, or check " +
            "the NAS's own disks, then take a backup under Administration › Backups (Back up now).");
    }

    private static async Task<RestoreTestHistory> RestoreTestHistoryAsync(HospitalDbContext db, CancellationToken ct)
    {
        var runs = db.Set<BackupRun>().AsNoTracking();
        var lastPassedAt = await runs.Where(r => r.RestoreTestPassed == true).MaxAsync(r => r.RestoreTestedAt, ct);
        var last = await runs.Where(r => r.RestoreTestedAt != null)
            .OrderByDescending(r => r.RestoreTestedAt)
            .Select(r => new { r.RestoreTestedAt, r.RestoreTestPassed, r.RestoreTestNote, r.FileName })
            .FirstOrDefaultAsync(ct);
        var oldest = await runs
            .Where(r => r.Status == BackupStatus.Succeeded && r.VerifiedAt != null && (r.Kind == BackupKind.Scheduled || r.Kind == BackupKind.Manual))
            .MinAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        return new RestoreTestHistory(lastPassedAt, last?.RestoreTestedAt, last?.RestoreTestPassed, last?.RestoreTestNote, last?.FileName, oldest);
    }

    private static string Local(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Sentence(string? text)
    {
        var trimmed = text?.Trim();
        return trimmed is null or { Length: 0 } ? string.Empty : trimmed.EndsWith('.') ? trimmed : trimmed + ".";
    }

    /// <summary>
    /// Backups switched off (critical), or no second copy (also critical): a blank value, a path that is not a full one (the service would
    /// read it from its own folder), one on the same drive or share as the backups (<paramref name="backupsDirectory"/>, where known), or a
    /// share on this very machine. Nothing on a training or test server.
    /// </summary>
    public static IReadOnlyList<HealthWarning> SetUpWarnings(BackupOptions backup, bool allowsSimulators, string? backupsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (allowsSimulators)
        {
            return [];
        }

        if (!backup.Enabled)
        {
            return
            [
                new(DisabledCode, "critical",
                    "Nightly backups are switched off (HealthCare360:Backup:Enabled is false in hc360.settings.json): no backup is made each night, so a disk " +
                    "failure, ransomware or a mistake loses everything since the last one, and System health checks none of the backups. Switch them back " +
                    "on and restart the HC360Server service."),
            ];
        }

        if (backup.SecondaryKind == BackupSecondaryKind.SyncedFolder)
        {
            return SecondCopyFault(backup.SecondaryDirectory, backupsDirectory, kind: BackupSecondaryKind.SyncedFolder) is { } synced
                ?
                [
                    new(NoSecondCopyCode, "critical",
                        (synced.Length == 0 ? string.Empty : synced + " ") +
                        "Backups are not copied off the server's own disk: the second copy is to be a folder the OneDrive client syncs " +
                        "(HealthCare360:Backup:SecondaryKind is SyncedFolder), but HealthCare360:Backup:SecondaryDirectory does not name one. Run " +
                        "Install-HC360Server.ps1 again with -SyncedBackupDir, as the deployment guide says (section 8)."),
                ]
                : [];
        }

        if (SecondCopyFault(backup.SecondaryDirectory, backupsDirectory) is { } fault)
        {
            return
            [
                new(NoSecondCopyCode, "critical",
                    (fault.Length == 0 ? string.Empty : fault + " ") +
                    "Backups are not copied off the server's own disk: no second disk or NAS is set (HealthCare360:Backup:SecondaryDirectory). If that disk " +
                    "fails, every backup goes with the database. Connect a USB disk or a NAS share and run Install-HC360Server.ps1 again with " +
                    "-SecondaryBackupDir, as the deployment guide says (section 3). An install made with -NoSecondaryBackup, which means going without a second copy, keeps this warning until one is set."),
            ];
        }

        return [];
    }

    /// <summary>
    /// Why <paramref name="secondary"/> is no second copy, or null when it is one. Windows path rules, on any platform the check
    /// runs on. A share counts as this server's own by its name or by any address the server has (<paramref name="localAddresses"/>,
    /// by default its network interfaces' addresses). Another drive letter is not another disk when it is a partition of the
    /// disk the backups are on (<paramref name="disksOf"/>: the physical disks a drive is on, by default as Windows reports
    /// them; a drive it names none for is judged by its letter alone). A folder the OneDrive client syncs
    /// (<paramref name="kind"/> <see cref="BackupSecondaryKind.SyncedFolder"/>) is a case of its own: it is on this server's
    /// own disk by design, so it must be a full path on a drive of this server, and it is not refused for sharing a disk
    /// with the backups; what shows it left the server is the cloud check and the lab PC's witness (<see cref="SystemHealthSyncedBackups"/>).
    /// </summary>
    internal static string? SecondCopyFault(
        string? secondary, string? backupsDirectory, Func<IEnumerable<IPAddress>>? localAddresses = null, Func<string, IReadOnlyCollection<int>?>? disksOf = null,
        BackupSecondaryKind kind = BackupSecondaryKind.Disk)
    {
        if (string.IsNullOrWhiteSpace(secondary))
        {
            return string.Empty;
        }

        var path = secondary.Trim();
        var root = VolumeRoot(path, out var host);
        if (kind == BackupSecondaryKind.SyncedFolder)
        {
            return root is not null && host is null
                ? null
                : $"The synced folder '{path}' is not a full path on a drive of this server (C:\\Users\\…\\OneDrive - …\\HC360-Backups).";
        }

        if (root is null)
        {
            return $"The second copy '{path}' is not a full path (a drive letter, or \\\\server\\share): the service would read it from its own folder.";
        }

        if (host is not null && IsThisMachine(host, localAddresses ?? InterfaceAddresses))
        {
            return $"The second copy '{path}' is a share on this server itself, which is no second copy.";
        }

        if (!string.IsNullOrWhiteSpace(backupsDirectory) && VolumeRoot(backupsDirectory.Trim(), out var ownHost) is { } own)
        {
            if (string.Equals(own, root, StringComparison.OrdinalIgnoreCase))
            {
                return $"The second copy '{path}' is on the same disk or share as the backups it should protect, which is no second copy.";
            }

            if (host is null && ownHost is null && (disksOf ?? PhysicalDisks) is var disks
                && disks(root) is { Count: > 0 } copyDisks && disks(own) is { Count: > 0 } ownDisks && copyDisks.Intersect(ownDisks).ToList() is [var shared, ..])
            {
                return string.Create(CultureInfo.InvariantCulture,
                    $"The second copy '{path}' is on another partition of the disk the backups are on (disk {shared}), which is no second copy.");
            }
        }

        return null;
    }

    /// <summary>The physical disks (Windows' disk numbers) a drive ("E:") is on; null where Windows does not say, or off Windows.</summary>
    private static IReadOnlyCollection<int>? PhysicalDisks(string drive)
    {
        if (!OperatingSystem.IsWindows() || drive.Length != 2 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':')
        {
            return null;
        }

        try
        {
            return WindowsPhysicalDisks(drive);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The disks under a drive letter's partitions, as WMI associates them (Win32_LogicalDiskToPartition).</summary>
    [SupportedOSPlatform("windows")]
    private static IReadOnlyCollection<int>? WindowsPhysicalDisks(string drive)
    {
        using var searcher = new ManagementObjectSearcher(
            $"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{drive}'}} WHERE AssocClass = Win32_LogicalDiskToPartition");
        var disks = new HashSet<int>();
        foreach (var item in searcher.Get())
        {
            using var partition = (ManagementObject)item;
            if (partition["DiskIndex"] is { } index)
            {
                disks.Add(Convert.ToInt32(index, CultureInfo.InvariantCulture));
            }
        }

        return disks.Count == 0 ? null : disks;
    }

    /// <summary>The drive ("C:") or share ("\\server\share") a full Windows path is on; null for any other path. Device paths (\\?\C:\, \\.\C:\) count as their drive.</summary>
    internal static string? VolumeRoot(string path, out string? uncHost)
    {
        uncHost = null;
        if (path.Length >= 4 && path[0] is '\\' or '/' && path[1] is '\\' or '/' && path[2] is '?' or '.' && path[3] is '\\' or '/')
        {
            path = path[4..];
            if (path.StartsWith("UNC\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith("UNC/", StringComparison.OrdinalIgnoreCase))
            {
                path = @"\\" + path[4..];
            }
        }

        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
        {
            return char.ToUpperInvariant(path[0]) + ":";
        }

        if (path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/')
        {
            var parts = path[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                uncHost = parts[0];
                return (@"\\" + parts[0] + "\\" + parts[1]).ToUpperInvariant();
            }
        }

        return null;
    }

    private static bool IsThisMachine(string host, Func<IEnumerable<IPAddress>> localAddresses)
    {
        var h = host.Trim().TrimEnd('.').ToUpperInvariant();
        if (h is "" or "LOCALHOST" or "::1" or "[::1]" or "0--1.IPV6-LITERAL.NET" || h.EndsWith(".LOCALHOST", StringComparison.Ordinal))
        {
            return true;
        }

        // An address: a loopback one, or one of this server's own (\\192.168.1.10\share on the server at 192.168.1.10).
        if (UncAddress(h) is { } address)
        {
            return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
                   || localAddresses().Any(own => SameAddress(own, address));
        }

        var machine = Environment.MachineName.ToUpperInvariant();
        if (h == machine || h.StartsWith(machine + ".", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            var dns = IPGlobalProperties.GetIPGlobalProperties();
            return !string.IsNullOrEmpty(dns.DomainName) && h == (dns.HostName + "." + dns.DomainName).ToUpperInvariant();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The address a UNC server name is, or null for a name: an IPv4 or IPv6 address, or Windows' IPv6 literal form
    /// ("fe80--1s4.ipv6-literal.net": dashes for colons, "s" before the zone).
    /// </summary>
    private static IPAddress? UncAddress(string host)
    {
        const string literal = ".IPV6-LITERAL.NET";
        var text = host.EndsWith(literal, StringComparison.Ordinal)
            ? host[..^literal.Length].Replace('-', ':').Replace('S', '%')
            : host.Trim('[', ']');
        return IPAddress.TryParse(text, out var address) ? address : null;
    }

    /// <summary>The same address, an IPv4 one written as IPv6 or not, whatever its IPv6 zone.</summary>
    private static bool SameAddress(IPAddress a, IPAddress b)
    {
        static byte[] Bytes(IPAddress address) => (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).GetAddressBytes();
        return Bytes(a).AsSpan().SequenceEqual(Bytes(b));
    }

    /// <summary>The addresses of this server's network interfaces; none when they cannot be read.</summary>
    private static IEnumerable<IPAddress> InterfaceAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .ToList();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>
    /// The disk that took the newest copies, where two or more disks have taken copies: a warning once it has taken every
    /// copy for longer than <paramref name="rotationDays"/>, counted from the first of them, with times in the hospital's
    /// <paramref name="zone"/>. Nothing while no disk takes copies (one away, none in: the failed copy's own warning says
    /// so, <see cref="BackupCopies"/>), and nothing with <paramref name="rotationDays"/> 0.
    /// </summary>
    public static HealthWarning? DiskWarning(IEnumerable<BackupCopy> copies, int rotationDays, DateTimeOffset now, TimeZoneInfo zone)
    {
        var known = copies.Where(c => c.Disk is not null).OrderByDescending(c => c.CopiedAt).ToList();
        if (rotationDays <= 0 || known.Select(c => c.Disk).Distinct().Count() < 2 || now - known[0].CopiedAt > BackupService.StaleAfter)
        {
            return null;
        }

        var disk = known[0].Disk;
        var since = known.TakeWhile(c => c.Disk == disk).Last().CopiedAt;
        var inPlace = now - since;
        if (inPlace <= TimeSpan.FromDays(rotationDays))
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(since, zone).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        var days = ((int)inPlace.TotalDays).ToString(CultureInfo.InvariantCulture);
        return new(DiskNotSwappedCode, "warning",
            $"The backup disk {disk} has taken every backup since {local}, {days} days, longer than the {rotationDays.ToString(CultureInfo.InvariantCulture)} " +
            "days after which the disks are swapped: swap it for the other backup disk, and keep this one away from the server, so that a fire, a theft or " +
            "ransomware cannot take every copy at once (HealthCare360:Backup:DiskRotationDays).");
    }
}
