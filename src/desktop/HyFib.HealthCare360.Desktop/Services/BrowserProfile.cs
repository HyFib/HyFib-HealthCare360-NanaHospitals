using System.IO;
using Serilog;

namespace HyFib.HealthCare360.Desktop.Services;

/// <summary>
/// The browser profile (WebView2 user data folder) this HC360 Desktop uses, held until it closes. Windows lets one
/// profile be shared only inside one Windows session, and a computer that serves several terminals (a vCloudPoint or
/// Remote Desktop host) can have the same Windows account signed in at two of them. So the first HC360 Desktop of the
/// account takes <c>WebView2</c>, and one opened while it runs in another session takes <c>WebView2-2</c>, and so on:
/// each opens, with its own sign-in, and neither shares cookies with the other.
/// </summary>
internal sealed class BrowserProfile : IDisposable
{
    internal const int Most = 64;

    private readonly FileStream? _held;

    private BrowserProfile(string folder, FileStream? held)
    {
        Folder = folder;
        _held = held;
    }

    public string Folder { get; }

    /// <summary>Takes the first profile under <paramref name="root"/> that no running HC360 Desktop holds.</summary>
    public static BrowserProfile Take(string root)
    {
        Directory.CreateDirectory(root);
        for (var number = 1; number <= Most; number++)
        {
            var folder = Path.Combine(root, number == 1 ? "WebView2" : $"WebView2-{number}");
            try
            {
                // Windows lets go of the file when the process ends, however it ends.
                return new BrowserProfile(folder, new FileStream(folder + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException)
            {
                // Held by HC360 Desktop in another session of this Windows account.
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Warning(ex, "The browser profile {Folder} could not be reserved", folder);
                break;
            }
        }

        return new BrowserProfile(Path.Combine(root, "WebView2"), null);
    }

    public void Dispose() => _held?.Dispose();
}
