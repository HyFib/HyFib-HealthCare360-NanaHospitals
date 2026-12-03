using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// Whether only administrators can change the hospital bundle's folder (review DK-1). HC360-Setup.exe runs what is in it
/// as Administrator: the guided installer, the PostgreSQL installer, and the steps that set the database's passwords. A
/// folder that other users may change (such as one made in C:\, where every signed-in user may change new folders) lets
/// any of them change those files first. START-HERE.txt has the bundle extracted into a folder made for administrators
/// alone; HC360-Setup.exe checks that it was, before it reads anything from it.
/// </summary>
internal static class BundleAccess
{
    // Administrators, SYSTEM and TrustedInstaller.
    private static readonly string[] Trusted =
        ["S-1-5-32-544", "S-1-5-18", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"];

    // CREATOR OWNER and OWNER RIGHTS: whoever owns the item, which the owner check covers.
    private static readonly string[] Owners = ["S-1-3-0", "S-1-3-4"];

    // What changes a file or a folder's content, its rights or its owner: write, append (or make folders), extended and
    // other attributes, delete what is in it, delete, change rights, take ownership; and GENERIC_WRITE, GENERIC_ALL.
    private const int Changes = 0x0002 | 0x0004 | 0x0010 | 0x0040 | 0x0100 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000;

    /// <summary>
    /// What is wrong with the rights of <paramref name="folder"/> and everything in it, as a message that says what to do,
    /// or null when only administrators can change any of it. Off Windows there are no such rights to check.
    /// </summary>
    public static string? Problem(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var runningAs = WindowsIdentity.GetCurrent().User?.Value;
        var items = new[] { folder }.Concat(Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories));
        foreach (var item in items)
        {
            FileSystemSecurity security = Directory.Exists(item)
                ? new DirectoryInfo(item).GetAccessControl()
                : new FileInfo(item).GetAccessControl();
            if (WhoElseMayChange(security, runningAs) is { } who)
            {
                return $"{item} can be changed by {who}, not only by administrators, so what HC360-Setup.exe would run as Administrator " +
                    "could have been changed. Install nothing from this folder. Make the folder for the bundle as START-HERE.txt says in " +
                    "step 1 (for administrators alone), extract the bundle's zip into it again, and run HC360-Setup.exe from there.";
            }
        }

        return null;
    }

    /// <summary>
    /// Who other than Administrators, SYSTEM, TrustedInstaller and the administrator running HC360-Setup.exe
    /// (<paramref name="runningAs"/>, who extracted the bundle as START-HERE.txt says) may change an item with
    /// <paramref name="security"/>: its owner, when that is someone else, or the first other account its rights let change
    /// it; null when nobody.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? WhoElseMayChange(FileSystemSecurity security, string? runningAs)
    {
        ArgumentNullException.ThrowIfNull(security);
        bool IsTrusted(string sid) => Trusted.Contains(sid) || string.Equals(sid, runningAs, StringComparison.Ordinal);
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !IsTrusted(owner.Value))
        {
            return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier someone ? $"its owner, {Name(someone)}" : "its owner";
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && rule.IdentityReference is SecurityIdentifier who
                && !IsTrusted(who.Value)
                && !Owners.Contains(who.Value)
                && ((int)rule.FileSystemRights & Changes) != 0)
            {
                return Name(who);
            }
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string Name(SecurityIdentifier sid)
    {
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return sid.Value;
        }
    }
}
