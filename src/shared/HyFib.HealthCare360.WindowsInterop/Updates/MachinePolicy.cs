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

    /// <summary>The largest policy read: a policy is a few lines of settings.</summary>
    public const int MaxLength = 1024 * 1024;

    /// <summary>
    /// The bytes of the policy at <paramref name="path"/> when it is IT's (see <see cref="MachinePolicy"/>); null when
    /// there is none, it is not IT's, it is too long, or its owner and rights cannot be read, and off Windows. Its rights
    /// are checked on the handle the bytes are read from, so the file read is the file checked, whatever happens to the
    /// name meanwhile.
    /// </summary>
    public static byte[]? ReadIfTrusted(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!IsTrusted(stream.GetAccessControl()) || stream.Length > MaxLength)
            {
                return null;
            }

            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A policy's text, from its bytes: UTF-8, with or without the byte order mark Windows PowerShell writes.</summary>
    public static string Text(byte[] policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var text = System.Text.Encoding.UTF8.GetString(policy);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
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
