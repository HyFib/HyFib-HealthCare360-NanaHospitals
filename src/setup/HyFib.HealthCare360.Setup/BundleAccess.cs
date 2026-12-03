using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// Whether only administrators can change the hospital bundle's folder (review DK-1). HC360-Setup.exe runs what is in it
/// as Administrator: the guided installer, the PostgreSQL installer, and the steps that set the database's passwords. A
/// folder that other users may change (such as one made in C:\, where every signed-in user may change new folders) lets
/// any of them change those files first; and a folder above it that they own, or may delete things in, lets them put
/// another folder in its place after the check. START-HERE.txt has the bundle extracted into a folder made for
/// administrators alone; HC360-Setup.exe checks that it was, before it reads anything from it.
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

    // What lets someone put another folder in place of one in a folder above the bundle: delete what is in it, delete it,
    // change its rights or owner; GENERIC_WRITE, GENERIC_ALL. Not making folders in it: every user may make one in C:\.
    private const int Replaces = 0x0040 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000;

    private const string Instead =
        "Install nothing from this folder. Make the folder for the bundle as START-HERE.txt says in step 1 (its rights replaced, " +
        "for administrators alone, in a folder of the drive itself such as C:\\HC360-Release), extract the bundle's zip into it, and " +
        "run HC360-Setup.exe from there.";

    /// <summary>
    /// What is wrong with the rights of <paramref name="folder"/>, everything in it and the folders above it, as a message
    /// that says what to do, or null when only administrators can change any of it. Off Windows there are no such rights.
    /// </summary>
    public static string? Problem(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        // A junction or link on the way would make the folder checked another than the one run from.
        for (var at = new DirectoryInfo(full); at.Parent is not null; at = at.Parent)
        {
            if (at.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"{at.FullName} is a junction or a link, so the folder checked could be another than the one run from. {Instead}";
            }
        }

        foreach (var item in new[] { full }.Concat(Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories)))
        {
            FileSystemSecurity security = Directory.Exists(item)
                ? new DirectoryInfo(item).GetAccessControl()
                : new FileInfo(item).GetAccessControl();
            if (WhoElseMayChange(security) is { } who)
            {
                return $"{item} can be changed by {who}, not only by administrators, so what HC360-Setup.exe would run as " +
                    $"Administrator could have been changed. {Instead}";
            }
        }

        for (var above = new DirectoryInfo(full).Parent; above is not null; above = above.Parent)
        {
            if (WhoElseMayReplace(above.GetAccessControl()) is { } who)
            {
                return $"{above.FullName}, a folder above the bundle's, can be changed by {who}, not only by administrators, so " +
                    $"another folder could be put in place of the bundle's. {Instead}";
            }
        }

        return null;
    }

    /// <summary>
    /// Who other than Administrators, SYSTEM and TrustedInstaller may change an item with <paramref name="security"/>: its
    /// owner, when that is someone else, or the first other account its rights let change it; null when nobody.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? WhoElseMayChange(FileSystemSecurity security) => WhoElse(security, Changes);

    /// <summary>
    /// Who other than Administrators, SYSTEM and TrustedInstaller could put another folder in place of one in a folder with
    /// <paramref name="security"/>: its owner, when that is someone else, or the first other account its rights let delete
    /// what is in it, delete it, or change its rights or owner; null when nobody. Making a folder in it, as every user may
    /// in C:\, is not such a right.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? WhoElseMayReplace(FileSystemSecurity security) => WhoElse(security, Replaces);

    [SupportedOSPlatform("windows")]
    private static string? WhoElse(FileSystemSecurity security, int rights)
    {
        ArgumentNullException.ThrowIfNull(security);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || !Trusted.Contains(owner.Value))
        {
            return owner is null ? "its owner" : $"its owner, {Name(owner)}";
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && rule.IdentityReference is SecurityIdentifier who
                && !Trusted.Contains(who.Value)
                && !Owners.Contains(who.Value)
                && ((int)rule.FileSystemRights & rights) != 0)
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
