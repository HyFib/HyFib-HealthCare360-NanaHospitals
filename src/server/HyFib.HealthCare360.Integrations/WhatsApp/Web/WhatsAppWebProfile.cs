using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// The WhatsApp Web browser's profile folder, under the HC360 data folder. It holds the linked device's keys, so it is a
/// secret: whoever can read it can read and send the hospital's WhatsApp messages. On Windows only the account the server
/// runs as, SYSTEM and the Administrators can open it, and nothing is inherited from the folder above; elsewhere only the
/// server's user. Its path is never logged, and errors about it never carry the path.
/// </summary>
internal static class WhatsAppWebProfile
{
    public static string PathIn(DataDirectories directories) => Path.Combine(directories.Root, "whatsapp-web", "profile");

    /// <summary>Makes the folder, if need be, and restricts who can open it.</summary>
    /// <exception cref="InvalidOperationException">It could not be made or protected (the message names no path).</exception>
    public static string Prepare(DataDirectories directories)
    {
        var path = PathIn(directories);
        try
        {
            var parent = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(parent);
            if (OperatingSystem.IsWindows())
            {
                Protect(new DirectoryInfo(parent));
                Directory.CreateDirectory(path);
            }
            else
            {
                const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                File.SetUnixFileMode(parent, OwnerOnly);
                Directory.CreateDirectory(path, OwnerOnly);
                File.SetUnixFileMode(path, OwnerOnly);
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or IdentityNotMappedException)
        {
            throw new InvalidOperationException(
                $"The WhatsApp Web profile folder could not be made or protected ({ex.GetType().Name}). Check the server account's rights on the HC360 data folder.");
        }
    }

    /// <summary>
    /// Deletes the folder and the linked device's keys in it. The browser's last processes may still be closing their
    /// files, so it tries a few times over a few seconds; false when something kept a file open throughout.
    /// </summary>
    public static async Task<bool> DeleteAsync(DataDirectories directories)
    {
        var path = PathIn(directories);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return true;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 7)
            {
                await Task.Delay(250 * (attempt + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Protect(DirectoryInfo folder)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var owners = new List<IdentityReference>
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        using (var current = WindowsIdentity.GetCurrent())
        {
            if (current.User is { } user)
            {
                owners.Add(user);
            }
        }

        foreach (var owner in owners)
        {
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        folder.SetAccessControl(security);
    }
}
