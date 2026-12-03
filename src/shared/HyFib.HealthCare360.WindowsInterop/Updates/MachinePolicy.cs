using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HyFib.HealthCare360.WindowsInterop.Updates;

/// <summary>
/// Whether IT wrote HC360 Desktop's machine policy (<c>%ProgramData%\HyFib\HC360Desktop\policy.json</c>). Any Windows
/// user may make a file in ProgramData, and a policy names the server and CA to trust, opens DevTools and turns
/// self-update off: so a policy is taken only when Administrators, SYSTEM or TrustedInstaller own it and nobody else may
/// change it, as Install-HC360Desktop.ps1 writes it. HC360 Desktop and its updater read nothing from another.
/// </summary>
public static class MachinePolicy
{
    // Administrators, SYSTEM and TrustedInstaller.
    private static readonly string[] TrustedOwners =
        ["S-1-5-32-544", "S-1-5-18", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"];

    // OWNER RIGHTS: the owner, who is one of the above.
    private const string OwnerRights = "S-1-3-4";

    // What changes a file, its rights or its owner (FileSystemRights Write, Delete, ChangePermissions, TakeOwnership), and
    // the generic rights that include writing (GENERIC_WRITE, GENERIC_ALL).
    private const int Changes = 0x0116 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000;

    /// <summary>
    /// Whether the policy at <paramref name="path"/> is IT's (see <see cref="MachinePolicy"/>): false when its owner and
    /// rights cannot be read, or off Windows.
    /// </summary>
    public static bool IsTrusted(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return IsTrusted(new FileInfo(path).GetAccessControl());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a file with <paramref name="security"/> is IT's: owned by Administrators, SYSTEM or TrustedInstaller, and no
    /// one else allowed to write it, delete it, or change its rights or owner.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool IsTrusted(FileSystemSecurity security)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !TrustedOwners.Contains(owner.Value))
        {
            return false;
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow
                || rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                || rule.IdentityReference is not SecurityIdentifier who
                || TrustedOwners.Contains(who.Value)
                || who.Value == OwnerRights)
            {
                continue;
            }

            if (((int)rule.FileSystemRights & Changes) != 0)
            {
                return false;
            }
        }

        return true;
    }
}
