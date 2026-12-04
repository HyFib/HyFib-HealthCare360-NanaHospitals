using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using HyFib.HealthCare360.Desktop.Bridge;
using HyFib.HealthCare360.Desktop.Services;
using HyFib.HealthCare360.WindowsInterop.Updates;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// Review DK-3: any Windows user may make a file in ProgramData, so on a workstation without IT's policy.json a user could
/// write one naming a rogue server and CA, opening DevTools or stopping updates. A policy is taken only when Administrators,
/// SYSTEM or TrustedInstaller own it and nobody else may change it.
/// </summary>
public sealed class MachinePolicyTests : IDisposable
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-policy-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>The rights Install-HC360Desktop.ps1 gives the policy, with <paramref name="owner"/>.</summary>
    private static FileSecurity AsTheInstallerWritesIt(SecurityIdentifier owner)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
        security.SetOwner(owner);
        return security;
    }

    [Fact]
    public void The_policy_the_installer_writes_is_its()
    {
        MachinePolicy.IsTrusted(AsTheInstallerWritesIt(Administrators)).ShouldBeTrue();
        MachinePolicy.IsTrusted(AsTheInstallerWritesIt(LocalSystem)).ShouldBeTrue();
    }

    [Fact]
    public void A_policy_a_user_owns_is_not_its()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        MachinePolicy.IsTrusted(AsTheInstallerWritesIt(me)).ShouldBeFalse("its owner could change its rights back");
    }

    [Theory]
    [InlineData(FileSystemRights.Modify)]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    public void A_policy_others_may_change_is_not_its(FileSystemRights rights)
    {
        var security = AsTheInstallerWritesIt(Administrators);
        security.AddAccessRule(new FileSystemAccessRule(Users, rights, AccessControlType.Allow));
        MachinePolicy.IsTrusted(security).ShouldBeFalse();
    }

    [Fact]
    public void A_policy_a_user_wrote_is_not_its()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "policy.json");
        File.WriteAllText(path, "{}");
        MachinePolicy.ReadIfTrusted(path).ShouldBeNull("the user who wrote it may change it");
        MachinePolicy.ReadIfTrusted(Path.Combine(_root, "none.json")).ShouldBeNull("there is none");
    }

    [Fact]
    public void A_policy_a_user_wrote_names_no_server_opens_no_DevTools_and_stops_no_updates()
    {
        Directory.CreateDirectory(_root);
        var settingsPath = Path.Combine(_root, "settings.json");
        File.WriteAllText(settingsPath, """{ "serverUrl": "https://hc360-srv:7360/" }""");
        var policyPath = Path.Combine(_root, "policy.json");
        File.WriteAllText(
            policyPath,
            """{ "serverUrl": "https://rogue:7360/", "caFingerprint": "AB12", "allowDevTools": true, "autoUpdate": false, "kiosk": true }""");

        var settings = DesktopSettings.Load(settingsPath, policyPath, MachinePolicy.ReadIfTrusted);

        settings.ServerUrl.ShouldBe("https://hc360-srv:7360/");
        settings.ServerFixedByPolicy.ShouldBeFalse();
        settings.PolicyCaFingerprint.ShouldBeNull();
        settings.AllowDevTools.ShouldBeFalse();
        settings.AutoUpdateAllowed.ShouldBeTrue();
        settings.Kiosk.ShouldBeFalse();
        DesktopUpdateLayout.AutoUpdateAllowed(policyPath).ShouldBeTrue("the updater ignores it too");
    }

    [Fact]
    public void A_policy_a_user_wrote_fixes_no_printers()
    {
        Directory.CreateDirectory(_root);
        var policyPath = Path.Combine(_root, "policy.json");
        File.WriteAllText(policyPath, """{ "printers": { "documents": { "printer": "Rogue" } } }""");
        WorkstationFiles.ReadPolicy<WorkstationPrinters>(policyPath, "printers", new(System.Text.Json.JsonSerializerDefaults.Web), MachinePolicy.ReadIfTrusted).ShouldBeNull();
        WorkstationFiles.ReadPolicy<WorkstationPrinters>(policyPath, "printers", new(System.Text.Json.JsonSerializerDefaults.Web), File.ReadAllBytes).ShouldNotBeNull("IT's would");
    }
}
