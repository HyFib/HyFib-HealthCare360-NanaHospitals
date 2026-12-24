namespace HyFib.HealthCare360.Setup.Tests;

/// <summary>
/// HC360-Setup.exe's bundle (<see cref="HospitalBundle"/>): it reads the bundle it sits in, checks the server package
/// against the release's SHA256SUMS.txt, extracts it as START-HERE.txt does, and starts the guided installer for a test
/// server from an unsigned build.
/// </summary>
public sealed class HospitalBundleTests
{
    [Fact]
    public void It_reads_the_bundle_it_sits_in()
    {
        using var folder = new BundleFolder(signed: true);

        var bundle = HospitalBundle.Read(folder.Path);

        (bundle.Name, bundle.Version, bundle.Runtime, bundle.Signed).ShouldBe(("HC360-Hospital-1.0.0-win-x64", "1.0.0", "win-x64", true));
        bundle.ServerZip.ShouldBe(folder.In("HC360-Server-1.0.0-win-x64.zip"));
        bundle.GuidedInstaller.ShouldBe(folder.In("HC360-Server-1.0.0-win-x64", "deploy", "Invoke-HC360Deployment.ps1"));
    }

    [Fact]
    public void Away_from_a_bundle_it_says_to_extract_the_whole_zip_first()
    {
        var empty = Directory.CreateTempSubdirectory("hc360-setup-");
        try
        {
            Should.Throw<InvalidOperationException>(() => HospitalBundle.Read(empty.FullName)).Message.ShouldContain("START-HERE.txt says in step 1");
        }
        finally
        {
            empty.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(@"..\..\Windows", "win-x64")]
    [InlineData("1.0.0", @"win-x64\..\..")]
    [InlineData("1.0", "win-x64")]
    public void A_version_or_runtime_that_is_not_a_releases_is_refused(string version, string runtime)
    {
        using var folder = new BundleFolder(version: version, runtime: runtime);

        Should.Throw<InvalidOperationException>(() => HospitalBundle.Read(folder.Path)).Message.ShouldContain("not a release's");
    }

    [Fact]
    public void It_finds_a_files_SHA_256_in_the_releases_SHA256SUMS()
    {
        const string sums = "AB12  HC360-Server-1.0.0-win-x64.zip\r\ncd34 *HC360-Desktop-1.0.0-win-x64.zip\n\n";

        HospitalBundle.ListedSha256(sums, "HC360-Server-1.0.0-win-x64.zip").ShouldBe("ab12");
        HospitalBundle.ListedSha256(sums, "HC360-Desktop-1.0.0-win-x64.zip").ShouldBe("cd34");
        HospitalBundle.ListedSha256(sums, "HC360-LabAgent-1.0.0-win-x64.zip").ShouldBeNull();
        HospitalBundle.ListedSha256(sums, "hc360-server-1.0.0-win-x64.zip").ShouldBeNull();
    }

    [Fact]
    public void The_server_package_is_checked_against_SHA256SUMS_before_anything_runs_from_it()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);

        Should.NotThrow(bundle.CheckServerPackage);

        var bytes = File.ReadAllBytes(folder.ServerZip);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(folder.ServerZip, bytes);
        Should.Throw<InvalidOperationException>(bundle.CheckServerPackage).Message.ShouldContain("does not match");
    }

    [Fact]
    public void A_package_SHA256SUMS_does_not_list_is_refused()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage(listed: false);

        Should.Throw<InvalidOperationException>(HospitalBundle.Read(folder.Path).CheckServerPackage).Message.ShouldContain("does not list");
    }

    [Fact]
    public void A_bundle_without_its_server_package_or_SHA256SUMS_is_not_whole()
    {
        using var folder = new BundleFolder();

        Should.Throw<InvalidOperationException>(HospitalBundle.Read(folder.Path).CheckServerPackage).Message.ShouldContain("not whole");
    }

    [Fact]
    public void The_server_package_is_extracted_beside_it_once()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);

        bundle.ExtractServerPackage().ShouldBeTrue();

        File.ReadAllText(bundle.GuidedInstaller).ShouldBe(BundleFolder.GuidedInstallerText);
        Directory.Exists(bundle.ServerFolder + ".extracting").ShouldBeFalse();
        bundle.ExtractServerPackage().ShouldBeFalse();
    }

    [Fact]
    public void A_folder_left_without_the_guided_installer_is_not_used()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);
        Directory.CreateDirectory(bundle.ServerFolder);

        Should.Throw<InvalidOperationException>(() => bundle.ExtractServerPackage()).Message.ShouldContain("Delete that folder");
    }

    [Fact]
    public void A_package_without_the_guided_installer_is_refused_and_leaves_nothing()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage([("server/HyFib.HealthCare360.Server.exe", "MZ")]);
        var bundle = HospitalBundle.Read(folder.Path);

        Should.Throw<InvalidOperationException>(() => bundle.ExtractServerPackage()).Message.ShouldContain("not an HC360 server package");

        Directory.Exists(bundle.ServerFolder).ShouldBeFalse();
        Directory.Exists(bundle.ServerFolder + ".extracting").ShouldBeFalse();
    }

    [Fact]
    public void An_entry_that_would_land_outside_the_package_folder_is_refused()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage([("deploy/Invoke-HC360Deployment.ps1", BundleFolder.GuidedInstallerText), ("../outside.txt", "x")]);
        var bundle = HospitalBundle.Read(folder.Path);

        Should.Throw<IOException>(() => bundle.ExtractServerPackage());

        File.Exists(folder.In("outside.txt")).ShouldBeFalse();
        Directory.Exists(bundle.ServerFolder).ShouldBeFalse();
        Directory.Exists(bundle.ServerFolder + ".extracting").ShouldBeFalse();
    }

    [Fact]
    public void An_unsigned_build_runs_the_guided_installer_for_a_test_server_unless_a_mode_is_given()
    {
        var unsigned = new HospitalBundle("bundle", "HC360-Hospital-1.0.0-win-x64-unsigned-0123456789", "1.0.0", "win-x64", Signed: false);
        var signed = unsigned with { Signed = true };

        unsigned.GuidedArguments([]).ShouldBe(["-Mode", "TestServer"]);
        unsigned.GuidedArguments(["-Plan"]).ShouldBe(["-Mode", "TestServer", "-Plan"]);
        unsigned.GuidedArguments(["-mode", "Live"]).ShouldBe(["-mode", "Live"]);
        unsigned.GuidedArguments(["-Mode:Live"]).ShouldBe(["-Mode:Live"]);
        signed.GuidedArguments([]).ShouldBeEmpty();
        signed.GuidedArguments(["-ConcurrentUsers", "40"]).ShouldBe(["-ConcurrentUsers", "40"]);
    }

    [Fact]
    public void Where_HC360_is_installed_the_guided_installer_updates_it_unless_an_installation_from_the_bundle_has_begun()
    {
        using var folder = new BundleFolder(build: 83);
        folder.AddServerPackage();
        var bundle = HospitalBundle.Read(folder.Path);

        bundle.VersionText.ShouldBe("1.0.0 (build 83)");
        bundle.GuidedArguments([], installed: true).ShouldBe(["-Mode", "Update"]);
        (bundle with { Signed = true }).GuidedArguments(["-Plan"], installed: true).ShouldBe(["-Mode", "Update", "-Plan"]);
        bundle.GuidedArguments(["-Mode", "TestServer"], installed: true).ShouldBe(["-Mode", "TestServer"]);

        // After the installation's restart, the next run goes on with it: HC360 is installed by then.
        var record = Directory.CreateDirectory(Path.Combine(bundle.ServerFolder, "deployment-record"));
        File.WriteAllText(Path.Combine(record.FullName, "deployment-state.json"), "{}");
        bundle.GuidedArguments([], installed: true).ShouldBe(["-Mode", "TestServer"]);
        (bundle with { Signed = true }).GuidedArguments([], installed: true).ShouldBeEmpty();
    }

    [Fact]
    public void A_bundle_made_without_a_build_number_has_none()
    {
        using var folder = new BundleFolder();
        folder.AddServerPackage();

        HospitalBundle.Read(folder.Path).VersionText.ShouldBe("1.0.0");
    }

    [Fact]
    public void The_guided_installer_runs_in_Windows_PowerShell_with_the_arguments_after_its_path()
    {
        var bundle = new HospitalBundle(Path.Combine("hospital", "bundle"), "HC360-Hospital-1.0.0-win-x64", "1.0.0", "win-x64", Signed: true);

        var start = bundle.GuidedInstallerStart("powershell.exe", ["-Plan"]);

        start.FileName.ShouldBe("powershell.exe");
        start.UseShellExecute.ShouldBeFalse();
        start.ArgumentList.ShouldBe(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", bundle.GuidedInstaller, "-Plan"]);
        start.WorkingDirectory.ShouldBe(Path.GetDirectoryName(bundle.GuidedInstaller));
    }
}
