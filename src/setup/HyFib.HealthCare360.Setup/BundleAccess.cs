using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// Whether only administrators can change the hospital bundle's folder (review DK-1). HC360-Setup.exe runs what is in it
/// as Administrator: the guided installer, the PostgreSQL installer, and the steps that set the database's passwords. A
/// folder that other users may change (such as one made in C:\, where every signed-in user may change new folders) lets
/// any of them change those files first; and a folder above it that they own, or may delete things in, lets them put
/// another folder in its place after the check. START-HERE.txt has the bundle extracted into a new folder in one made for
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
        "Install nothing from this folder. Extract the bundle as START-HERE.txt says in step 1, into a new folder in " +
        "C:\\HC360-Release (a folder of the computer's own disk, for administrators alone), and run HC360-Setup.exe from there.";

    /// <summary>
    /// What is wrong with where <paramref name="folder"/> is and with the rights of it, everything in it and the folders
    /// above it, as a message that says what to do, or null when only administrators can change any of it. Off Windows
    /// there are no such rights.
    /// </summary>
    public static string? Problem(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        // A share, a mapped or substituted drive, or a removable disk: the folders above it are not this computer's, or
        // are not what their drive letter says.
        if (full.StartsWith(@"\\", StringComparison.Ordinal)
            || Path.GetPathRoot(full) is not { } root
            || new DriveInfo(root).DriveType != DriveType.Fixed)
        {
            return $"{full} is not on a fixed disk of this computer. {Instead}";
        }

        // A junction or link on the way would make the folder checked another than the one run from.
        for (var at = new DirectoryInfo(full); at.Parent is not null; at = at.Parent)
        {
            if (at.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"{at.FullName} is a junction or a link, so the folder checked could be another than the one run from. {Instead}";
            }
        }

        if (!string.Equals(FinalPath(full), LongPath(full), StringComparison.OrdinalIgnoreCase))
        {
            return $"{full} is reached through a substituted drive, a link or a mount point, so the folder checked could be another than the one run from. {Instead}";
        }

        var runningAs = RunsUnsplit() ? WindowsIdentity.GetCurrent().User?.Value : null;
        var pending = new Stack<string>([full]);
        while (pending.TryPop(out var item))
        {
            var info = new DirectoryInfo(item);
            var isFolder = info.Exists;
            if (isFolder && info.Attributes.HasFlag(FileAttributes.ReparsePoint) && item != full)
            {
                return $"{item} is a junction or a link: a folder of the bundle may be none. {Instead}";
            }

            FileSystemSecurity security = isFolder ? info.GetAccessControl() : new FileInfo(item).GetAccessControl();
            if (WhoElseMayChange(security, runningAs) is { } who)
            {
                return $"{item} can be changed by {who}, not only by administrators, so what HC360-Setup.exe would run as " +
                    $"Administrator could have been changed. {Instead}";
            }

            if (isFolder)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(item))
                {
                    pending.Push(child);
                }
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
    /// owner, when that is someone else, or the first other account its rights let change it; null when nobody. An owner
    /// that is <paramref name="runningAs"/>, the administrator running HC360-Setup.exe when their programs never run split
    /// (<see cref="RunsUnsplit"/>), is accepted: files they extract are theirs when User Account Control is off. Their
    /// rights are not: a folder of their own (their profile) is refused.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? WhoElseMayChange(FileSystemSecurity security, string? runningAs = null) => WhoElse(security, Changes, runningAs);

    /// <summary>
    /// Who other than Administrators, SYSTEM and TrustedInstaller could put another folder in place of one in a folder with
    /// <paramref name="security"/>: its owner, when that is someone else, or the first other account its rights let delete
    /// what is in it, delete it, or change its rights or owner; null when nobody. Making a folder in it, as every user may
    /// in C:\, is not such a right.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? WhoElseMayReplace(FileSystemSecurity security) => WhoElse(security, Replaces, null);

    /// <summary>
    /// Why HC360-Setup.exe must not go on from <paramref name="folder"/> when it runs away from a bundle, or null: Windows
    /// loads a program's libraries from its own folder first, so nobody but administrators and the account that runs it may
    /// put a file there. Their own Downloads folder is fine; a folder all staff share is not, nor another account's.
    /// </summary>
    public static string? OwnFolderProblem(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return $"This program was started from a shared folder, {full}. Copy it into the Downloads folder of {identity.Name}, on this computer, and start it there.";
        }

        return WhoElse(new DirectoryInfo(full).GetAccessControl(), Changes, identity.User?.Value, alsoTheirRights: true) is { } who
            ? $"{who} may put files in {full}, where this program was started, and it runs as Administrator. Copy it into the Downloads folder " +
              $"of {identity.Name}, the administrator it runs as, and start it there, signed in to Windows as {identity.Name}."
            : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? WhoElse(FileSystemSecurity security, int rights, string? runningAs, bool alsoTheirRights = false)
    {
        ArgumentNullException.ThrowIfNull(security);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || !(Trusted.Contains(owner.Value) || string.Equals(owner.Value, runningAs, StringComparison.Ordinal)))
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
                && !(alsoTheirRights && string.Equals(who.Value, runningAs, StringComparison.Ordinal))
                && ((int)rule.FileSystemRights & rights) != 0)
            {
                return Name(who);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether HC360-Setup.exe runs with a token elevated by default (TokenElevationType 1: User Account Control off, or the
    /// built-in Administrator unfiltered), the only case where an item its account owns shows that an administrator made it.
    /// When the account's programs run split, an unelevated one of them could have made an item that keeps the account the
    /// right to change its rights.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static bool RunsUnsplit()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            && NativeMethods.GetTokenInformation(identity.Token, TokenElevationType, out var type, sizeof(int), out _)
            && type == 1;
    }

    private const int TokenElevationType = 18;

    /// <summary><paramref name="path"/> in its long form, short (8.3) names such as RUNNER~1 written out.</summary>
    [SupportedOSPlatform("windows")]
    internal static string LongPath(string path)
    {
        var buffer = new char[32768];
        var length = NativeMethods.GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return length == 0 || length >= buffer.Length ? path : new string(buffer, 0, (int)length);
    }

    /// <summary>
    /// The path Windows reaches <paramref name="folder"/> by, through any substituted drive, link or mount point, as
    /// GetFinalPathNameByHandle gives it (without its \\?\); null when it cannot tell.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static string? FinalPath(string folder)
    {
        using var handle = NativeMethods.CreateFileW(
            folder, NativeMethods.FileReadAttributes, NativeMethods.ShareAll, IntPtr.Zero, NativeMethods.OpenExisting,
            NativeMethods.BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new char[32768];
        var length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
            : path;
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

    private static class NativeMethods
    {
        public const uint FileReadAttributes = 0x80;
        public const uint ShareAll = 0x7;
        public const uint OpenExisting = 3;
        public const uint BackupSemantics = 0x02000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern SafeFileHandle CreateFileW(
            string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint length);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetTokenInformation(IntPtr token, int informationClass, out int information, int length, out int returned);
    }
}
