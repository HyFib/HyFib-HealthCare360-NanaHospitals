using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HyFib.HealthCare360.Setup.Tests;

/// <summary>
/// Review DK-1: START-HERE.txt had the bundle extracted to C:\HC360-Release, which every signed-in user may change, and
/// HC360-Setup.exe ran what was there as Administrator, reusing a copy of the server package extracted before without
/// checking it. Now it runs nothing from a folder others may change, and uses an extracted copy only while it holds what
/// the checked package holds.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BundleAccessTests
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier AuthenticatedUsers = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);

    private const InheritanceFlags Both = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>The folder as START-HERE.txt has it made: administrators change it, users read it.</summary>
    private static DirectorySecurity ForAdministrators()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, Both, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, Both, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, Both, PropagationFlags.None, AccessControlType.Allow));
        security.SetOwner(Administrators);
        return security;
    }

    [Fact]
    public void A_folder_for_administrators_alone_is_accepted()
    {
        BundleAccess.WhoElseMayChange(ForAdministrators()).ShouldBeNull();

        var withCreatorOwner = ForAdministrators();
        withCreatorOwner.AddAccessRule(new FileSystemAccessRule(
            CreatorOwner, FileSystemRights.FullControl, Both, PropagationFlags.InheritOnly, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(withCreatorOwner).ShouldBeNull("CREATOR OWNER applies to what administrators make in it");
    }

    [Fact]
    public void A_folder_in_C_that_authenticated_users_may_change_is_refused()
    {
        // What a folder made in C:\ inherits: Authenticated Users may change what is in it.
        var security = ForAdministrators();
        security.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, FileSystemRights.Modify, Both, PropagationFlags.None, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(security).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(FileSystemRights.CreateFiles)]
    [InlineData(FileSystemRights.CreateDirectories)]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    public void Any_right_to_change_it_is_refused(FileSystemRights rights)
    {
        var security = ForAdministrators();
        security.AddAccessRule(new FileSystemAccessRule(Users, rights, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(security).ShouldNotBeNull();
    }

    [Fact]
    public void A_folder_another_user_owns_is_refused()
    {
        var security = ForAdministrators();
        security.SetOwner(Users);
        BundleAccess.WhoElseMayChange(security).ShouldNotBeNull().ShouldStartWith("its owner");
    }

    [Fact]
    public void Even_the_administrator_running_it_may_not_own_it()
    {
        // A bundle extracted without elevation, into the administrator's own profile, is theirs and not Administrators'.
        var me = WindowsIdentity.GetCurrent().User!;
        var security = ForAdministrators();
        security.SetOwner(me);
        BundleAccess.WhoElseMayChange(security).ShouldNotBeNull();
    }

    [Fact]
    public void A_bundle_whose_folders_are_the_user_running_it_is_refused()
    {
        // The test's own temporary folder, in the user's profile, which the user owns: what the running-administrator
        // exception let through.
        using var folder = new BundleFolder();
        BundleAccess.Problem(folder.Path).ShouldNotBeNull().ShouldContain("START-HERE.txt");
    }

    // Review: a user who made C:\HC360-Release first could keep a right of their own on it, or have the right to delete
    // folders in it, and put another bundle in place of the checked one after the check.
    [Fact]
    public void A_folder_above_that_someone_else_owns_is_refused()
    {
        var above = ForAdministrators();
        above.SetOwner(Users);
        BundleAccess.WhoElseMayReplace(above).ShouldNotBeNull().ShouldStartWith("its owner");
    }

    [Theory]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.FullControl)]
    public void A_folder_above_in_which_someone_else_may_replace_the_bundles_is_refused(FileSystemRights rights)
    {
        var above = ForAdministrators();
        above.AddAccessRule(new FileSystemAccessRule(Users, rights, AccessControlType.Allow));
        BundleAccess.WhoElseMayReplace(above).ShouldNotBeNull();
    }

    [Fact]
    public void A_drive_root_where_users_may_only_make_folders_is_accepted()
    {
        // C:\ as Windows sets it up: Authenticated Users may make folders in it (that folder alone), and change what they
        // make there (inherited only, by what they make).
        var root = new DirectorySecurity();
        root.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        root.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, Both, PropagationFlags.None, AccessControlType.Allow));
        root.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, Both, PropagationFlags.None, AccessControlType.Allow));
        root.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, Both, PropagationFlags.None, AccessControlType.Allow));
        root.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, FileSystemRights.AppendData, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        root.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, FileSystemRights.Modify, Both, PropagationFlags.InheritOnly, AccessControlType.Allow));
        root.SetOwner(new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"));
        BundleAccess.WhoElseMayReplace(root).ShouldBeNull();
        BundleAccess.WhoElseMayChange(root).ShouldNotBeNull("the bundle's own folder must not let users make anything in it");
    }

    [Fact]
    public void A_bundle_reached_through_a_junction_is_refused()
    {
        using var folder = new BundleFolder();
        var link = folder.Path + "-link";
        try
        {
            // A junction needs no privilege, unlike a symbolic link: mklink /J.
            var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{folder.Path}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            made.WaitForExit();
            Directory.Exists(link).ShouldBeTrue();
            BundleAccess.Problem(link).ShouldNotBeNull().ShouldContain("junction");
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }
        }
    }

    [Fact]
    public void A_bundle_in_a_folder_users_may_change_is_refused()
    {
        using var folder = new BundleFolder();
        var directory = new DirectoryInfo(folder.Path);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Modify, Both, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);

        BundleAccess.Problem(folder.Path).ShouldNotBeNull().ShouldContain("START-HERE.txt");
    }

    [Fact]
    public void An_extracted_copy_changed_since_is_not_used()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);
        bundle.ExtractServerPackage().ShouldBeTrue();
        File.WriteAllText(Path.Combine(bundle.ServerFolder, "server", "HyFib.HealthCare360.Server.exe"), "MX");

        Should.Throw<InvalidOperationException>(() => bundle.ExtractServerPackage()).Message.ShouldContain("was changed or added");
    }

    [Fact]
    public void An_extracted_copy_with_a_file_added_is_not_used()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);
        bundle.ExtractServerPackage().ShouldBeTrue();
        File.WriteAllText(Path.Combine(bundle.ServerFolder, "server", "version.dll"), "MZ");

        Should.Throw<InvalidOperationException>(() => bundle.ExtractServerPackage()).Message.ShouldContain("version.dll");
    }

    [Fact]
    public void The_guided_installers_record_and_kit_beside_the_package_are_expected()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);
        bundle.ExtractServerPackage().ShouldBeTrue();
        Directory.CreateDirectory(Path.Combine(bundle.ServerFolder, "deployment-record", "evidence"));
        File.WriteAllText(Path.Combine(bundle.ServerFolder, "deployment-record", "deployment-state.json"), "{}");
        Directory.CreateDirectory(Path.Combine(bundle.ServerFolder, "workstation-kit"));
        File.WriteAllText(Path.Combine(bundle.ServerFolder, "workstation-kit", "INSTALL-WORKSTATIONS.txt"), "kit");

        bundle.ExtractServerPackage().ShouldBeFalse();
    }
}
