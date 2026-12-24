using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace HyFib.HealthCare360.Setup;

/// <summary>What HC360-Setup.exe reaches of the computer it runs on, apart from its console and its own folder.</summary>
/// <param name="PowerShell">Windows PowerShell, which runs the guided installer.</param>
/// <param name="FolderProblem">What is wrong with the rights of a bundle's folder, or null (<see cref="BundleAccess.Problem"/>).</param>
internal sealed record SetupHost(string PowerShell, Func<string, string?> FolderProblem)
{
    /// <summary>Whether HC360 is installed on this computer: a bundle then updates it.</summary>
    public Func<bool> Installed { get; init; } = () => false;

    /// <summary>What is wrong with the folder this program runs from away from a bundle, or null (<see cref="BundleAccess.OwnFolderProblem"/>).</summary>
    public Func<string, string?> OwnFolderProblem { get; init; } = _ => null;

    /// <summary>Takes the bundle from its downloaded zip; null where it may only run from an extracted bundle.</summary>
    public ReleaseZip? Zips { get; init; }

    /// <summary>Runs a program in this window, and returns its exit code.</summary>
    public Func<ProcessStartInfo, int> Start { get; init; } = start =>
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{start.FileName} did not start.");
        process.WaitForExit();
        return process.ExitCode;
    };
}

/// <summary>
/// HC360-Setup.exe: starts a server installation, or an update of the server installed, from the hospital bundle it sits
/// in. It checks that only administrators can change the bundle's folder (<see cref="BundleAccess"/>), checks the server
/// package against SHA256SUMS.txt, extracts it (or checks the copy extracted before against it), and runs the guided
/// installer in Windows PowerShell in this window, passing on the arguments it was given (-Plan, -ConcurrentUsers 40,
/// -SecondaryBackupDir 'E:\HC360-Backups' ...). The guided installer keeps the record: an installation asks before each
/// step, an update once. Its exit code is this program's. Away from a bundle, it takes the bundle from the zip as it was
/// downloaded (<see cref="ReleaseZip"/>), and runs the HC360-Setup.exe in it.
/// </summary>
internal static class SetupProgram
{
    /// <summary>This program's own switch, not passed on: no "Press Enter" at the end, for a script.</summary>
    public const string NoPause = "--no-pause";

    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, TextReader input, string folder, SetupHost host)
    {
        var pause = !args.Contains(NoPause, StringComparer.OrdinalIgnoreCase);
        var given = args.Where(argument => !argument.Equals(NoPause, StringComparison.OrdinalIgnoreCase)).ToList();
        int code;
        try
        {
            code = host.Zips is { } zips && !File.Exists(Path.Combine(folder, "bundle.json"))
                ? RunFromZip(zips, given, output, input, folder, host)
                : RunBundle(given, output, folder, host);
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

    private static int RunBundle(List<string> given, TextWriter output, string folder, SetupHost host)
    {
        // Before anything is read from it: what it holds runs as Administrator.
        if (host.FolderProblem(folder) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        var bundle = HospitalBundle.Read(folder);
        var updates = bundle.Updates(given, host.Installed());
        output.WriteLine($"HyFib HealthCare360 {bundle.VersionText}: server {(updates ? "update" : "setup")} from {bundle.Name}");
        output.WriteLine((bundle.Signed, updates) switch
        {
            (true, false) => "HyFib's signed release: it installs the hospital's live server.",
            (true, true) => "HyFib's signed release: it updates the hospital's live server, or a test server.",
            (false, false) => "AN UNSIGNED BUILD, NOT A RELEASE: it installs a test server, never the hospital's live server.",
            (false, true) => "AN UNSIGNED BUILD, NOT A RELEASE: it updates a test server, never the hospital's live server.",
        });
        bundle.CheckOnlyListed();
        bundle.CheckServerPackage();
        output.WriteLine($"{Path.GetFileName(bundle.ServerZip)} matches its SHA-256 in SHA256SUMS.txt.");
        output.WriteLine(bundle.ExtractServerPackage()
            ? $"It is extracted to {bundle.ServerFolder}."
            : $"{bundle.ServerFolder}, extracted before, still holds what it does.");

        output.WriteLine(updates
            ? "HC360 is installed on this computer, so the guided installer updates it. It keeps its record in"
            : "The guided installer starts. It asks before each step, and keeps its record in");
        output.WriteLine($"{Path.Combine(bundle.ServerFolder, "deployment-record")}.");
        output.WriteLine();
        return host.Start(bundle.GuidedInstallerStart(host.PowerShell, bundle.GuidedArguments(given, host.Installed())));
    }

    private static int RunFromZip(ReleaseZip zips, List<string> given, TextWriter output, TextReader input, string folder, SetupHost host)
    {
        if (host.OwnFolderProblem(folder) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        string? named = null;
        if (given.FindIndex(argument => argument.Equals(ReleaseZip.ZipArgument, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at)
        {
            named = at + 1 < given.Count ? given[at + 1] : throw new InvalidOperationException($"{ReleaseZip.ZipArgument} needs the path of the bundle's zip after it.");
            given.RemoveRange(at, 2);
        }

        var updates = host.Installed();
        output.WriteLine($"HyFib HealthCare360: {(updates ? "update of the server on this computer" : "server setup")}");
        output.WriteLine();
        var zip = zips.Find(folder, named);
        if (ReleaseZip.AskSha256(zip, updates, output, input) is not { } sha256)
        {
            output.WriteLine("Stopped. Nothing was changed.");
            return 1;
        }

        var bundle = HospitalBundle.Read(zips.Extract(zip, sha256, DateTime.Now, output));
        if (!File.Exists(bundle.SetupExe))
        {
            throw new InvalidOperationException($"The bundle has no {Path.GetFileName(bundle.SetupExe)}: it is not whole. Ask HyFib for it again.");
        }

        output.WriteLine();
        // The bundle's own, which knows its guided installer. The operator gave the zip's SHA-256: an update asks nothing more.
        var start = new ProcessStartInfo(bundle.SetupExe) { UseShellExecute = false, WorkingDirectory = bundle.Folder };
        foreach (var argument in given)
        {
            start.ArgumentList.Add(argument);
        }

        if (updates)
        {
            start.ArgumentList.Add("-Confirmed");
        }

        start.ArgumentList.Add(NoPause);
        return host.Start(start);
    }
}
