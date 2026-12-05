using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The settings' check of a synced folder as the backups' second copy, at start-up (SRS BKS-01, BKS-03): Windows path rules
/// on any system, as the server runs on Windows. A folder that would put the keys in OneDrive, or that HC360 could not move
/// files into by a rename, stops the server with the setting to change.
/// </summary>
public sealed class BackupSecondaryTests
{
    private static PlatformOptions Options(Action<BackupOptions>? change = null)
    {
        var options = new PlatformOptions { DataDirectory = @"C:\HC360Data" };
        options.Backup.SecondaryKind = BackupSecondaryKind.SyncedFolder;
        options.Backup.SecondaryDirectory = @"C:\Users\hc360backup\OneDrive - Nana Hospitals\HC360-Backups";
        change?.Invoke(options.Backup);
        return options;
    }

    [Fact]
    public void A_synced_folder_on_the_data_drive_with_the_default_staging_folder_passes()
    {
        BackupSecondary.Problems(Options()).ShouldBeEmpty();
    }

    [Fact]
    public void A_disk_is_not_checked_here()
    {
        BackupSecondary.Problems(Options(b => (b.SecondaryKind, b.SecondaryDirectory) = (BackupSecondaryKind.Disk, @"\\nas\backups"))).ShouldBeEmpty();
    }

    [Fact]
    public void A_synced_folder_must_be_named()
    {
        BackupSecondary.Problems(Options(b => b.SecondaryDirectory = null)).ShouldHaveSingleItem().ShouldContain("does not name the folder");
    }

    [Fact]
    public void A_share_is_not_a_synced_folder()
    {
        BackupSecondary.Problems(Options(b => b.SecondaryDirectory = @"\\nas\OneDrive\HC360")).ShouldContain(p => p.Contains("this server's own disk", StringComparison.Ordinal));
    }

    [Fact]
    public void The_staging_folder_must_be_on_the_synced_folders_drive_so_the_move_is_a_rename()
    {
        var problems = BackupSecondary.Problems(Options(b => b.SyncedFolder.StagingDirectory = @"D:\HC360-Staging"));

        problems.ShouldHaveSingleItem().ShouldContain("same drive as the synced folder");
        BackupSecondary.Problems(Options(b => b.SyncedFolder.StagingDirectory = @"C:\HC360-Staging")).ShouldBeEmpty();
    }

    [Fact]
    public void The_staging_folder_must_be_outside_the_synced_folder()
    {
        BackupSecondary.Problems(Options(b => b.SyncedFolder.StagingDirectory = @"C:\Users\hc360backup\OneDrive - Nana Hospitals\HC360-Backups\staging"))
            .ShouldContain(p => p.Contains("must be outside the synced folder", StringComparison.Ordinal));
    }

    [Fact]
    public void A_synced_folder_that_holds_or_is_inside_the_data_directory_would_upload_the_keys_and_is_refused()
    {
        BackupSecondary.Problems(Options(b => b.SecondaryDirectory = @"C:\HC360Data\keys\..\backups-sync"))
            .ShouldContain(p => p.Contains("recovery key", StringComparison.Ordinal));
        BackupSecondary.Problems(Options(b => b.SecondaryDirectory = @"C:\"))
            .ShouldContain(p => p.Contains("recovery key", StringComparison.Ordinal));
        BackupSecondary.Problems(Options(b => (b.Directory, b.SyncedFolder.StagingDirectory) = (@"C:\Users\hc360backup\OneDrive - Nana Hospitals\HC360-Backups\server", @"C:\Staging")))
            .ShouldContain(p => p.Contains("backup folder", StringComparison.Ordinal));
    }

    [Fact]
    public void A_synced_folder_is_never_append_only()
    {
        BackupSecondary.Problems(Options(b => b.SecondaryAppendOnly = true)).ShouldHaveSingleItem().ShouldContain("SecondaryAppendOnly");
    }

    [Fact]
    public void The_sidecars_are_refreshed_no_more_often_than_every_fifteen_minutes()
    {
        BackupSecondary.Problems(Options(b => b.SyncedFolder.SidecarRefreshMinutes = 1)).ShouldHaveSingleItem().ShouldContain("SidecarRefreshMinutes is 1");
        BackupSecondary.Problems(Options(b => b.SyncedFolder.SidecarRefreshMinutes = 15)).ShouldBeEmpty();
    }

    [Fact]
    public void The_cloud_check_needs_the_document_copys_app_registration_and_a_drive()
    {
        var problems = BackupSecondary.Problems(Options(b => b.SyncedFolder.CloudPath = "HC360-Backups"));

        problems.ShouldContain(p => p.Contains("no app registration", StringComparison.Ordinal));
        problems.ShouldContain(p => p.Contains("no drive is", StringComparison.Ordinal));
        BackupSecondary.Problems(Options(b => b.SyncedFolder.CloudPath = "HC360:Backups")).ShouldContain(p => p.Contains("CloudPath is 'HC360:Backups'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_synced_folders_retention_and_thresholds_must_be_in_range()
    {
        var problems = BackupSecondary.Problems(Options(b =>
        {
            b.SyncedFolder.Retention = new BackupRetentionOptions { Daily = 0, Weekly = -1, Monthly = 0 };
            b.SyncedFolder.LabCopyStaleHours = 0;
        }));

        problems.ShouldContain(p => p.Contains("Retention:Daily is 0", StringComparison.Ordinal));
        problems.ShouldContain(p => p.Contains("Retention:Weekly is -1", StringComparison.Ordinal));
        problems.ShouldContain(p => p.Contains("LabCopyStaleHours is 0", StringComparison.Ordinal));
    }

    [Fact]
    public void The_server_refuses_to_start_on_a_synced_folder_that_would_upload_the_keys()
    {
        PlatformOptionsValidator.Problems(Options(b => b.SecondaryDirectory = @"C:\HC360Data")).ShouldContain(p => p.Contains("recovery key", StringComparison.Ordinal));
    }

    [Fact]
    public void Paths_are_compared_by_folder_ignoring_case_and_separators()
    {
        BackupSecondary.IsSameOrInside(@"C:\Data\Keys", @"c:/data").ShouldBeTrue();
        BackupSecondary.IsSameOrInside(@"C:\Data", @"C:\Data\").ShouldBeTrue();
        BackupSecondary.IsSameOrInside(@"C:\DataSync", @"C:\Data").ShouldBeFalse();
        BackupSecondary.Overlap(@"C:\Data", @"C:\Data\Keys").ShouldBeTrue();
    }
}
