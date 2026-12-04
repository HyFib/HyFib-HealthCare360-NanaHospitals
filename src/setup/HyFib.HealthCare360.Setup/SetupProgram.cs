using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// HC360-Setup.exe: starts a server installation from the hospital bundle it sits in. It checks that only administrators
/// can change the bundle's folder (<see cref="BundleAccess"/>), checks the server package against SHA256SUMS.txt, extracts
/// it (or checks the copy extracted before against it), and runs the guided installer in Windows PowerShell in this window, passing on
/// the arguments it was given (-Plan, -ConcurrentUsers 40, -SecondaryBackupDir 'E:\HC360-Backups' ...). The guided
/// installer asks before each step and keeps the record. Its exit code is this program's.
/// </summary>
internal static class SetupProgram
{
    /// <summary>This program's own switch, not passed on: no "Press Enter" at the end, for a script.</summary>
    public const string NoPause = "--no-pause";

    /// <param name="folderProblem">What is wrong with the rights of the bundle's folder, or null (<see cref="BundleAccess.Problem"/>).</param>
    public static int Run(
        IReadOnlyList<string> args, TextWriter output, TextWriter error, TextReader input, string folder, string powerShell,
        Func<string, string?> folderProblem)
    {
        var pause = !args.Contains(NoPause, StringComparer.OrdinalIgnoreCase);
        var given = args.Where(argument => !argument.Equals(NoPause, StringComparison.OrdinalIgnoreCase)).ToArray();
        int code;
        try
        {
            // Before anything is read from it: what it holds runs as Administrator.
            if (folderProblem(folder) is { } problem)
            {
                throw new InvalidOperationException(problem);
            }

            var bundle = HospitalBundle.Read(folder);
            output.WriteLine($"HyFib HealthCare360 {bundle.Version}: server setup from {bundle.Name}");
            output.WriteLine(bundle.Signed
                ? "HyFib's signed release: it installs the hospital's live server."
                : "AN UNSIGNED BUILD, NOT A RELEASE: it installs a test server, never the hospital's live server.");
            bundle.CheckOnlyListed();
            bundle.CheckServerPackage();
            output.WriteLine($"{Path.GetFileName(bundle.ServerZip)} matches its SHA-256 in SHA256SUMS.txt.");
            output.WriteLine(bundle.ExtractServerPackage()
                ? $"It is extracted to {bundle.ServerFolder}."
                : $"{bundle.ServerFolder}, extracted before, still holds what it does.");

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
