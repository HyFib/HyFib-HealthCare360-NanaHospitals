namespace HyFib.HealthCare360.Setup.Tests;

/// <summary>
/// HC360-Setup.exe end to end (<see cref="SetupProgram"/>), with a stand-in for Windows PowerShell: it checks and
/// extracts the server package, runs the guided installer with the arguments it was given, ends with its exit code, and
/// keeps its window open on Enter.
/// </summary>
public sealed class SetupProgramTests
{
    [Fact]
    public void It_checks_and_extracts_the_server_package_then_runs_the_guided_installer_and_ends_with_its_exit_code()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var tools = Directory.CreateTempSubdirectory("hc360-setup-shell-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("");

            var code = SetupProgram.Run(["-Plan", SetupProgram.NoPause], output, error, input, folder.Path, new SetupHost(FakePowerShell(tools.FullName), _ => null));

            code.ShouldBe(7, error.ToString());
            output.ToString().ShouldContain("AN UNSIGNED BUILD");
            output.ToString().ShouldContain("matches its SHA-256 in SHA256SUMS.txt");
            output.ToString().ShouldNotContain("Press Enter");
            var arguments = File.ReadAllText(Path.Combine(tools.FullName, "arguments.txt"));
            arguments.ShouldContain("-NoProfile -ExecutionPolicy Bypass -File");
            arguments.ShouldContain("Invoke-HC360Deployment.ps1 -Mode TestServer -Plan");
            arguments.ShouldNotContain(SetupProgram.NoPause);
            File.Exists(HospitalBundle.Read(folder.Path).GuidedInstaller).ShouldBeTrue();
        }
        finally
        {
            tools.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_damaged_package_runs_nothing()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        File.AppendAllText(folder.ServerZip, "x");
        var tools = Directory.CreateTempSubdirectory("hc360-setup-shell-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("");

            SetupProgram.Run([SetupProgram.NoPause], output, error, input, folder.Path, new SetupHost(FakePowerShell(tools.FullName), _ => null)).ShouldBe(1);

            error.ToString().ShouldContain("does not match");
            File.Exists(Path.Combine(tools.FullName, "arguments.txt")).ShouldBeFalse();
            Directory.Exists(HospitalBundle.Read(folder.Path).ServerFolder).ShouldBeFalse();
        }
        finally
        {
            tools.Delete(recursive: true);
        }
    }

    [Fact]
    public void Away_from_a_bundle_it_says_what_to_do_and_waits_for_Enter_before_its_window_closes()
    {
        var empty = Directory.CreateTempSubdirectory("hc360-setup-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("\n");

            SetupProgram.Run([], output, error, input, empty.FullName, new SetupHost("powershell.exe", _ => null)).ShouldBe(1);

            error.ToString().ShouldContain("START-HERE.txt says in step 1");
            output.ToString().ShouldContain("Press Enter to close this window.");
            input.ReadLine().ShouldBeNull();
        }
        finally
        {
            empty.Delete(recursive: true);
        }
    }

    // Review DK-1: what the bundle holds runs as Administrator, so nothing runs from a folder others may change.
    [Fact]
    public void A_folder_others_may_change_runs_nothing_and_extracts_nothing()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var tools = Directory.CreateTempSubdirectory("hc360-setup-shell-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("");

            SetupProgram.Run([SetupProgram.NoPause], output, error, input, folder.Path, new SetupHost(FakePowerShell(tools.FullName), _ => "Users may change it."))
                .ShouldBe(1);

            error.ToString().ShouldContain("Users may change it.");
            File.Exists(Path.Combine(tools.FullName, "arguments.txt")).ShouldBeFalse();
            Directory.Exists(HospitalBundle.Read(folder.Path).ServerFolder).ShouldBeFalse();
        }
        finally
        {
            tools.Delete(recursive: true);
        }
    }

    [Fact]
    public void Where_HC360_is_installed_the_guided_installer_updates_it()
    {
        using var folder = new BundleFolder(build: 83);
        folder.AddServerPackage();
        var tools = Directory.CreateTempSubdirectory("hc360-setup-shell-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("");

            var host = new SetupHost(FakePowerShell(tools.FullName), _ => null) { Installed = () => true };
            SetupProgram.Run(["-Confirmed", SetupProgram.NoPause], output, error, input, folder.Path, host).ShouldBe(7, error.ToString());

            output.ToString().ShouldContain("HyFib HealthCare360 1.0.0 (build 83): server update");
            output.ToString().ShouldContain("it updates a test server, never the hospital's live server");
            File.ReadAllText(Path.Combine(tools.FullName, "arguments.txt")).ShouldContain("Invoke-HC360Deployment.ps1 -Mode Update -Confirmed");
        }
        finally
        {
            tools.Delete(recursive: true);
        }
    }

    // Stands in for Windows PowerShell: writes the arguments it was given to arguments.txt beside itself, and ends with
    // exit code 7.
    private static string FakePowerShell(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(folder, "fake-powershell.cmd");
            File.WriteAllText(cmd, "@echo off\r\n>\"%~dp0arguments.txt\" echo %*\r\nexit /b 7\r\n");
            return cmd;
        }

        var sh = Path.Combine(folder, "fake-powershell.sh");
        File.WriteAllText(sh, "#!/bin/sh\necho \"$@\" > \"$(dirname \"$0\")/arguments.txt\"\nexit 7\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }
}
