using System.IO;
using HyFib.HealthCare360.Desktop.Services;
using Microsoft.Win32;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>HC360 asks who is there once the person at the screen may have changed (<see cref="SharedScreen"/>).</summary>
public sealed class SharedScreenTests
{
    [Theory]
    [InlineData(SessionSwitchReason.SessionLock, true)]
    [InlineData(SessionSwitchReason.RemoteDisconnect, true)]
    [InlineData(SessionSwitchReason.ConsoleDisconnect, true)]
    [InlineData(SessionSwitchReason.SessionUnlock, false)]
    [InlineData(SessionSwitchReason.RemoteConnect, false)]
    [InlineData(SessionSwitchReason.ConsoleConnect, false)]
    public void Leaving_the_Windows_session_locks_the_staff_app(SessionSwitchReason reason, bool left) =>
        SharedScreen.IsLeft(reason).ShouldBe(left);

    [Fact]
    public void The_staff_app_uses_the_names_HC360_Desktop_uses()
    {
        var web = Path.Combine(RepositoryRoot(), "src", "web");

        File.ReadAllText(Path.Combine(web, "packages", "core", "src", "auth", "session.ts"))
            .ShouldContain("const KEPT_USE = 'hc360:last-use';");
        SharedScreen.ForgetLastUse.ShouldContain("localStorage.removeItem('hc360:last-use')");
        File.ReadAllText(Path.Combine(web, "apps", "staff", "src", "shell", "lockSync.ts"))
            .ShouldContain($"onBridgeEvent('{SharedScreen.LeftEvent}'");
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "web")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository was not found above the tests.");
    }
}
