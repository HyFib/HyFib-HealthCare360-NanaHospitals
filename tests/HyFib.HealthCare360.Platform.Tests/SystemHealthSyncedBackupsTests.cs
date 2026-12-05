using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// System health of the backups' second copy in a folder the OneDrive client syncs (SRS BKS-02). The folder is on the
/// server's own disk, so it counts only once something shows the backups left it: OneDrive holding the newest backup, as
/// the cloud check asks Microsoft Graph, and a lab PC's witness finding a recent backup whole in its own copy. Neither set
/// up is critical; a source falling behind is a warning while the other still shows a copy, and critical once none does.
/// The synced folder is not refused for being on the backups' own disk, which it is by design.
/// </summary>
public sealed class SystemHealthSyncedBackupsTests
{
    private const string Folder = @"C:\Users\hc360svc\OneDrive - Nana Hospitals\HC360-Backups";
    private const string NewestId = "hc360-20270115-013000-scheduled";
    private const string VerifiedId = "hc360-20270114-013000-scheduled";

    private static readonly DateTimeOffset Now = new(2027, 1, 15, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void With_neither_the_cloud_check_nor_a_lab_witness_nothing_shows_the_copy_left_the_server_which_is_critical()
    {
        foreach (var newest in new[] { Newest(TimeSpan.FromHours(4)), null })
        {
            var warning = Warnings(Options(), newest).ShouldHaveSingleItem();

            (warning.Code, warning.Severity).ShouldBe((SystemHealthSyncedBackups.NoEvidenceCode, "critical"));
            warning.Message.ShouldContain(Folder);
            warning.Message.ShouldContain("nothing shows they leave it");
            warning.Message.ShouldContain("-BackupSyncedFolder", customMessage: "how to set up the lab PC's witness");
            warning.Message.ShouldContain("HealthCare360:Backup:SyncedFolder:CloudPath", customMessage: "how to set up the cloud check");
        }
    }

    [Fact]
    public void The_newest_backup_confirmed_in_onedrive_is_evidence_enough()
    {
        Warnings(Options(cloud: true), Newest(TimeSpan.FromHours(30), confirmed: Now.AddHours(-29))).ShouldBeEmpty();
    }

    [Fact]
    public void A_backup_not_yet_confirmed_has_the_hours_set_and_then_is_critical_with_what_the_check_found()
    {
        var options = Options(cloud: true);
        Warnings(options, Newest(TimeSpan.FromHours(11))).ShouldBeEmpty("OneDrive is given HealthCare360:Backup:SyncedFolder:CloudConfirmHours to upload it");

        const string found = "3 of its 6 files are confirmed in OneDrive; 3 are not there yet (the first, db/hc360-20270115-013000-scheduled.hc360bak).";
        var unconfirmed = Warnings(options, Newest(TimeSpan.FromHours(13), problem: found)).ShouldHaveSingleItem();
        (unconfirmed.Code, unconfirmed.Severity).ShouldBe((SystemHealthSyncedBackups.CloudUnconfirmedCode, "critical"), "nothing else shows a copy off the server");
        unconfirmed.Message.ShouldContain(NewestId);
        unconfirmed.Message.ShouldContain("12 hours");
        unconfirmed.Message.ShouldContain(found);
        unconfirmed.Message.ShouldContain("signed in");

        Warnings(options, Newest(TimeSpan.FromHours(13))).ShouldHaveSingleItem().Message.ShouldContain("has not been able to ask OneDrive yet");
        Warnings(options, Newest(TimeSpan.FromHours(13), manifest: false)).ShouldHaveSingleItem().Message
            .ShouldContain("its manifest was not written to the synced folder");
    }

    [Fact]
    public void A_lab_witness_that_found_a_recent_backup_whole_is_evidence_enough()
    {
        Warnings(Options(), Newest(TimeSpan.FromHours(4)), Witness(TimeSpan.FromHours(28))).ShouldBeEmpty();
    }

    [Fact]
    public void A_lab_copy_older_than_the_hours_set_is_critical_alone_and_a_warning_beside_a_copy_confirmed_in_onedrive()
    {
        var stale = Witness(TimeSpan.FromHours(40));

        var alone = Warnings(Options(), Newest(TimeSpan.FromHours(4)), stale).ShouldHaveSingleItem();
        (alone.Code, alone.Severity).ShouldBe((SystemHealthSyncedBackups.LabCopyStaleCode, "critical"));
        alone.Message.ShouldContain("newer than 36 hours");
        alone.Message.ShouldContain($"LAB-PC-1 last found {VerifiedId} whole");

        var beside = Warnings(Options(cloud: true), Newest(TimeSpan.FromHours(4), confirmed: Now.AddHours(-3)), stale).ShouldHaveSingleItem();
        (beside.Code, beside.Severity).ShouldBe((SystemHealthSyncedBackups.LabCopyStaleCode, "warning"), "OneDrive holds the newest backup");
    }

    [Fact]
    public void A_backup_unconfirmed_in_onedrive_is_a_warning_while_the_lab_pc_holds_a_recent_one()
    {
        var warning = Warnings(Options(cloud: true), Newest(TimeSpan.FromHours(13)), Witness(TimeSpan.FromHours(28))).ShouldHaveSingleItem();

        (warning.Code, warning.Severity).ShouldBe((SystemHealthSyncedBackups.CloudUnconfirmedCode, "warning"));
    }

    [Fact]
    public void Both_behind_are_both_critical()
    {
        var warnings = Warnings(Options(cloud: true), Newest(TimeSpan.FromHours(13)), Witness(TimeSpan.FromHours(40)));

        warnings.Select(w => (w.Code, w.Severity)).ShouldBe(
            [(SystemHealthSyncedBackups.CloudUnconfirmedCode, "critical"), (SystemHealthSyncedBackups.LabCopyStaleCode, "critical")]);
    }

    [Fact]
    public void A_witness_that_checked_another_manifest_or_found_nothing_whole_does_not_count_and_says_why()
    {
        var changed = Warnings(Options(), Newest(TimeSpan.FromHours(4)), Witness(TimeSpan.FromHours(4), matches: false)).ShouldHaveSingleItem();
        (changed.Code, changed.Severity).ShouldBe((SystemHealthSyncedBackups.LabCopyStaleCode, "critical"), "a manifest HC360 did not write proves nothing");
        changed.Message.ShouldContain("not the one HC360 wrote");

        var nothing = Warnings(Options(), Newest(TimeSpan.FromHours(4)),
            Witness(TimeSpan.Zero, verified: false, notDownloaded: 12, problems: ["db/hc360-20270115-013000-scheduled.hc360bak is missing.", "The vault is full."]))
            .ShouldHaveSingleItem();
        nothing.Message.ShouldContain("LAB-PC-1 has found no backup whole yet");
        nothing.Message.ShouldContain("12 files are online-only there: set the folder to \"Always keep on this device\"");
        nothing.Message.ShouldContain("db/hc360-20270115-013000-scheduled.hc360bak is missing (and 1 more)");

        Warnings(Options(), Newest(TimeSpan.FromHours(4)), Witness(TimeSpan.FromHours(4), matches: null)).ShouldBeEmpty(
            "a backup HC360 no longer has a record of is taken on the witness's word");
    }

    [Fact]
    public void Nothing_is_said_of_a_disk_or_nas_second_copy_of_backups_switched_off_or_of_a_training_server()
    {
        var disk = Options();
        disk.Backup.SecondaryKind = BackupSecondaryKind.Disk;
        Warnings(disk, Newest(TimeSpan.FromHours(4))).ShouldBeEmpty();

        var off = Options();
        off.Backup.Enabled = false;
        Warnings(off, Newest(TimeSpan.FromHours(4))).ShouldBeEmpty("backup.disabled says it");

        var training = Options();
        training.SeedDemoData = true;
        Warnings(training, Newest(TimeSpan.FromHours(4))).ShouldBeEmpty();
    }

    [Fact]
    public void A_synced_folder_is_a_full_path_on_this_server_and_is_not_refused_for_sharing_the_backups_disk()
    {
        const string backups = @"C:\HC360\backups";
        SystemHealthBackups.SecondCopyFault(Folder, backups, () => [], _ => [0], BackupSecondaryKind.SyncedFolder)
            .ShouldBeNull("the OneDrive folder is on the server's own disk by design");
        SystemHealthBackups.SecondCopyFault(Folder, backups, () => [], _ => [0]).ShouldNotBeNull("as a disk, the same drive as the backups is refused");
        SystemHealthBackups.SecondCopyFault(@"\\NAS\HC360-Backups", backups, kind: BackupSecondaryKind.SyncedFolder).ShouldNotBeNull()
            .ShouldContain("not a full path on a drive of this server");
        SystemHealthBackups.SecondCopyFault(@"OneDrive\HC360-Backups", backups, kind: BackupSecondaryKind.SyncedFolder).ShouldNotBeNull()
            .ShouldContain("not a full path on a drive of this server");

        var synced = new BackupOptions { SecondaryKind = BackupSecondaryKind.SyncedFolder, SecondaryDirectory = Folder };
        SystemHealthBackups.SetUpWarnings(synced, allowsSimulators: false, backups).ShouldBeEmpty();

        var none = SystemHealthBackups.SetUpWarnings(new BackupOptions { SecondaryKind = BackupSecondaryKind.SyncedFolder }, allowsSimulators: false, backups)
            .ShouldHaveSingleItem();
        (none.Code, none.Severity).ShouldBe((SystemHealthBackups.NoSecondCopyCode, "critical"));
        none.Message.ShouldContain("-SyncedBackupDir");
        SystemHealthBackups.SetUpWarnings(new BackupOptions { SecondaryKind = BackupSecondaryKind.SyncedFolder, SecondaryDirectory = @"\\NAS\x" }, false, backups)
            .ShouldHaveSingleItem().Message.ShouldContain(@"The synced folder '\\NAS\x' is not a full path");
    }

    private static IReadOnlyList<HealthWarning> Warnings(PlatformOptions options, SyncedRunEvidence? newest, params BackupWitnessDto[] witnesses) =>
        SystemHealthSyncedBackups.Warnings(options, new SyncedEvidence(newest, witnesses), Now, TimeZoneInfo.Utc);

    /// <summary>A live server's backups to a synced folder; with the cloud check set up when <paramref name="cloud"/>.</summary>
    private static PlatformOptions Options(bool cloud = false)
    {
        var options = new PlatformOptions();
        options.Backup.SecondaryKind = BackupSecondaryKind.SyncedFolder;
        options.Backup.SecondaryDirectory = Folder;
        if (cloud)
        {
            options.Backup.SyncedFolder.CloudPath = "HC360-Backups";
            options.DocumentCopy = new DocumentCopyOptions
            {
                TenantId = FakeGraph.Tenant,
                ClientId = FakeGraph.ClientId,
                CertificateThumbprint = new string('A', 40),
                DriveId = FakeGraph.DriveId,
            };
        }

        return options;
    }

    /// <summary>The newest backup copied to the folder, made <paramref name="ago"/>, as the cloud check left it.</summary>
    private static SyncedRunEvidence Newest(TimeSpan ago, DateTimeOffset? confirmed = null, string? problem = null, bool manifest = true) =>
        new(NewestId, Now - ago, Now - ago + TimeSpan.FromMinutes(20), manifest ? new string('a', 64) : null, confirmed,
            confirmed ?? (problem is null ? null : Now.AddMinutes(-5)), problem);

    /// <summary>LAB-PC-1's newest report: it found whole a backup made <paramref name="age"/> ago, unless not <paramref name="verified"/>.</summary>
    private static BackupWitnessDto Witness(TimeSpan age, bool? matches = true, bool verified = true, int notDownloaded = 0, IReadOnlyList<string>? problems = null) =>
        new(Guid.NewGuid(), "LAB-PC-1", Now.AddMinutes(-10), false, NewestId, verified ? VerifiedId : null, verified ? Now - age : null, verified ? matches : null,
            verified ? Now.AddMinutes(-15) : null, verified ? 6 : 0, verified ? 40_000 : 0, notDownloaded, problems ?? [], 40_000, 120L << 30, verified ? 1 : 0);
}
