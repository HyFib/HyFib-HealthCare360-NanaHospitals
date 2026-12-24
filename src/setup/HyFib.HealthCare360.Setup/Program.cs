using HyFib.HealthCare360.Setup;
using Microsoft.Win32;

// Windows PowerShell 5.1, which every Windows the server runs on has, as the guided installer is tested in.
var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
var host = new SetupHost(powerShell, BundleAccess.Problem);
if (OperatingSystem.IsWindows())
{
    var disk = Path.GetPathRoot(Environment.SystemDirectory)!;
    var profiles = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? Path.Combine(disk, "Users");
    host = host with
    {
        Installed = IsInstalled,
        OwnFolderProblem = BundleAccess.OwnFolderProblem,
        Zips = new ReleaseZip(Path.Combine(disk, "HC360-Release"), ReleaseZip.MakeReleaseFolder, ReleaseZip.DownloadFolders(profiles)),
    };
}

return SetupProgram.Run(args, Console.Out, Console.Error, Console.In, AppContext.BaseDirectory, host);

// The service Install-HC360Server.ps1 registers.
static bool IsInstalled()
{
    if (!OperatingSystem.IsWindows())
    {
        return false;
    }

    using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HC360Server");
    return service is not null;
}
