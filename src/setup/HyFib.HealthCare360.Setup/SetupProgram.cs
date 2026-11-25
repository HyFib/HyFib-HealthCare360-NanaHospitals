using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// HC360-Setup.exe: starts a server installation from the hospital bundle it sits in. It checks the server package
/// against SHA256SUMS.txt, extracts it, and runs the guided installer in Windows PowerShell in this window, passing on
/// the arguments it was given (-Plan, -ConcurrentUsers 40, -SecondaryBackupDir 'E:\HC360-Backups' ...). The guided
/// installer asks before each step and keeps the record. Its exit code is this program's.
/// </summary>
internal static class SetupProgram
{
    /// <summary>This program's own switch, not passed on: no "Press Enter" at the end, for a script.</summary>
    public const string NoPause = "--no-pause";

    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, TextReader input, string folder, string powerShell)
    {
        var pause = !args.Contains(NoPause, StringComparer.OrdinalIgnoreCase);
        var given = args.Where(argument => !argument.Equals(NoPause, StringComparison.OrdinalIgnoreCase)).ToArray();
        int code;
        try
        {
            var bundle = HospitalBundle.Read(folder);
            output.WriteLine($"HyFib HealthCare360 {bundle.Version}: server setup from {bundle.Name}");
            output.WriteLine(bundle.Signed
                ? "HyFib's signed release: it installs the hospital's live server."
                : "AN UNSIGNED BUILD, NOT A RELEASE: it installs a test server, never the hospital's live server.");
            bundle.CheckServerPackage();
            output.WriteLine($"{Path.GetFileName(bundle.ServerZip)} matches its SHA-256 in SHA256SUMS.txt.");
            if (bundle.ExtractServerPackage())
            {
                output.WriteLine($"It is extracted to {bundle.ServerFolder}.");
            }

            output.WriteLine("The guided installer starts. It asks before each step, and keeps its record in");
            output.WriteLine($"{Path.Combine(bundle.ServerFolder, "deployment-record")}.");
            output.WriteLine();
            using var process = Process.Start(bundle.GuidedInstallerStart(powerShell, bundle.GuidedArguments(given)))
                ?? throw new InvalidOperationException($"Windows PowerShell ({powerShell}) did not start.");
            process.WaitForExit();
            code = process.ExitCode;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or Win32Exception)
        {
            error.WriteLine(e.Message);
            code = 1;
        }

        if (pause)
        {
            output.WriteLine();
            output.WriteLine("Press Enter to close this window.");
            input.ReadLine();
        }

        return code;
    }
}
