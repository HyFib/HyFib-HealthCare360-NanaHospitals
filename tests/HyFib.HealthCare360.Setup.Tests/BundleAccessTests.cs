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
        BundleAccess.WhoElseMayChange(ForAdministrators(), null).ShouldBeNull();

        var withCreatorOwner = ForAdministrators();
        withCreatorOwner.AddAccessRule(new FileSystemAccessRule(
            CreatorOwner, FileSystemRights.FullControl, Both, PropagationFlags.InheritOnly, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(withCreatorOwner, null).ShouldBeNull("CREATOR OWNER applies to what administrators make in it");
    }

    [Fact]
    public void A_folder_in_C_that_authenticated_users_may_change_is_refused()
    {
        // What a folder made in C:\ inherits: Authenticated Users may change what is in it.
        var security = ForAdministrators();
        security.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, FileSystemRights.Modify, Both, PropagationFlags.None, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(security, null).ShouldNotBeNull();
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
        BundleAccess.WhoElseMayChange(security, null).ShouldNotBeNull();
    }

    [Fact]
    public void A_folder_another_user_owns_is_refused()
    {
        var security = ForAdministrators();
        security.SetOwner(Users);
        BundleAccess.WhoElseMayChange(security, null).ShouldNotBeNull().ShouldStartWith("its owner");
    }

    [Fact]
    public void The_administrator_running_it_may_own_and_change_it()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var security = ForAdministrators();
        security.SetOwner(me);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, Both, PropagationFlags.None, AccessControlType.Allow));
        BundleAccess.WhoElseMayChange(security, me.Value).ShouldBeNull();
        BundleAccess.WhoElseMayChange(security, null).ShouldNotBeNull("anyone else is someone else");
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
