using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace HyFib.HealthCare360.Setup.Tests;

/// <summary>
/// The bundle taken from its zip as it was downloaded (<see cref="ReleaseZip"/>): found, checked against the SHA-256 the
/// operator gives, extracted into a folder of administrators' alone, and its own HC360-Setup.exe run. Nothing is extracted
/// or run without the right SHA-256.
/// </summary>
public sealed class ReleaseZipTests : IDisposable
{
    private const string Name = "HC360-Hospital-1.0.0-build83-win-x64-unsigned-0123456789";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hc360-zip-");
    private readonly List<ProcessStartInfo> _started = [];

    public void Dispose() => _root.Delete(recursive: true);

    private string Downloads => Directory.CreateDirectory(Path.Combine(_root.FullName, "Users", "it", "Downloads")).FullName;

    private string Program => Directory.CreateDirectory(Path.Combine(_root.FullName, "HC360 Update")).FullName;

    private string Release => Path.Combine(_root.FullName, "HC360-Release");

    private ReleaseZip Zips => new(Release, path => Directory.CreateDirectory(path), ReleaseZip.DownloadFolders(Path.Combine(_root.FullName, "Users")));

    private SetupHost Host(bool installed = true) => new("powershell.exe", _ => null)
    {
        Installed = () => installed,
        Zips = Zips,
        Start = start =>
        {
            _started.Add(start);
            return 5;
        },
    };

    private (int Code, string Output, string Error) Run(string typed, SetupHost? host = null, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var input = new StringReader(typed);
        var code = SetupProgram.Run([.. args, SetupProgram.NoPause], output, error, input, Program, host ?? Host());
        return (code, output.ToString(), error.ToString());
    }

    // As GitHub makes the zip of a run's bundle: the bundle's folder in it.
    private static string MakeZip(string folder, string name = Name, bool setup = true, bool manifest = true)
    {
        var path = Path.Combine(folder, name + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string file, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry($"{Name}/{file}").Open());
                writer.Write(text);
            }

            Add("START-HERE.txt", name);
            if (manifest)
            {
                Add("bundle.json", $$"""{ "Bundle": "{{Name}}", "Version": "1.0.0", "Runtime": "win-x64", "Build": 83, "Signed": false, "Files": [] }""");
            }

            if (setup)
            {
                Add("HC360-Setup-1.0.0-win-x64.exe", "MZ");
            }
        }

        return path;
    }

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void The_downloaded_zip_is_checked_extracted_and_its_own_setup_run_with_no_more_questions()
    {
        var zip = MakeZip(Downloads);

        var (code, output, error) = Run(Sha256(zip) + "\n");

        code.ShouldBe(5, error);
        output.ShouldContain($"Found {Name}.zip");
        output.ShouldContain("HC360 stops for everyone while it updates");
        var start = _started.ShouldHaveSingleItem();
        start.FileName.ShouldBe(Path.Combine(start.WorkingDirectory, "HC360-Setup-1.0.0-win-x64.exe"));
        start.FileName.ShouldStartWith(Release);
        start.ArgumentList.ShouldBe(["-Confirmed", SetupProgram.NoPause]);
        File.Exists(start.FileName).ShouldBeTrue();
        // The copy it made of the zip goes; the download stays.
        Directory.EnumerateFiles(Release, "*.zip", SearchOption.AllDirectories).ShouldBeEmpty();
        File.Exists(zip).ShouldBeTrue();
    }

    [Fact]
    public void The_SHA_256_may_be_pasted_with_spaces_capitals_and_its_name()
    {
        var sha256 = Sha256(MakeZip(Downloads));

        Run($"\uFEFF  sha256:{sha256[..32].ToUpperInvariant()} {sha256[32..]}\u200B \n").Code.ShouldBe(5);
    }

    [Fact]
    public void A_zip_with_another_SHA_256_runs_nothing_and_leaves_nothing()
    {
        MakeZip(Downloads);

        var (code, _, error) = Run(new string('a', 64) + "\n");

        code.ShouldBe(1);
        error.ShouldContain("is not the file HyFib sent");
        error.ShouldContain("Nothing was changed");
        _started.ShouldBeEmpty();
        Directory.EnumerateFileSystemEntries(Release).ShouldBeEmpty();
    }

    [Fact]
    public void Without_a_SHA_256_it_stops()
    {
        MakeZip(Downloads);

        var (code, output, _) = Run("\n");

        code.ShouldBe(1);
        output.ShouldContain("Stopped. Nothing was changed.");
        _started.ShouldBeEmpty();
        Directory.Exists(Release).ShouldBeFalse();
    }

    [Fact]
    public void What_is_no_SHA_256_is_asked_for_again_three_times_at_most()
    {
        var sha256 = Sha256(MakeZip(Downloads));

        Run($"yes\n{sha256}\n").Code.ShouldBe(5);
        var (code, output, _) = Run($"yes\n{sha256[..63]}\nno\n{sha256}\n");

        code.ShouldBe(1);
        output.ShouldContain("it has 63 letters and digits, not 64");
        _started.Count.ShouldBe(1);
    }

    [Fact]
    public void The_newest_bundle_is_taken_wherever_it_is_and_no_other_zip()
    {
        var older = MakeZip(Program, "HC360-Hospital-1.0.0-build82-win-x64");
        var newer = MakeZip(Downloads);
        var other = Path.Combine(Downloads, "photos.zip");
        File.WriteAllText(other, "x");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-1));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddHours(-1));

        Zips.Find(Program, null).FullName.ShouldBe(newer);
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow);
        Zips.Find(Program, null).FullName.ShouldBe(older);
        Zips.Find(Program, other).FullName.ShouldBe(other);
    }

    [Fact]
    public void A_zip_may_be_named_and_other_arguments_go_to_the_guided_installer()
    {
        var zip = MakeZip(_root.FullName);

        Run(Sha256(zip) + "\n", Host(installed: false), ReleaseZip.ZipArgument, zip, "-ConcurrentUsers", "60").Code.ShouldBe(5);

        // Nothing is installed here, so there is nothing to update: the guided installer asks before each step.
        _started.ShouldHaveSingleItem().ArgumentList.ShouldBe(["-ConcurrentUsers", "60", SetupProgram.NoPause]);
    }

    [Fact]
    public void With_no_bundle_anywhere_it_says_what_to_download_and_where_it_looked()
    {
        var (code, _, error) = Run("");

        code.ShouldBe(1);
        error.ShouldContain("Download the zip HyFib sent into Downloads");
        error.ShouldContain("START-HERE.txt says in step 1");
    }

    [Theory]
    [InlineData(false, true, "holds no hospital bundle")]
    [InlineData(true, false, "has no HC360-Setup-1.0.0-win-x64.exe")]
    public void A_zip_that_is_no_whole_bundle_runs_nothing(bool manifest, bool setup, string says)
    {
        var zip = MakeZip(Downloads, setup: setup, manifest: manifest);

        var (code, _, error) = Run(Sha256(zip) + "\n");

        code.ShouldBe(1);
        error.ShouldContain(says);
        _started.ShouldBeEmpty();
    }

    // Review DK-1: Windows loads a program's libraries from its own folder first, and this one runs as Administrator.
    [Fact]
    public void From_a_folder_others_may_put_files_in_it_does_nothing()
    {
        var zip = MakeZip(Downloads);

        var (code, output, error) = Run(Sha256(zip) + "\n", Host() with { OwnFolderProblem = _ => "Users may put files here." });

        code.ShouldBe(1);
        error.ShouldContain("Users may put files here.");
        output.ShouldNotContain("Found");
        _started.ShouldBeEmpty();
    }

    [Fact]
    public void The_release_folder_is_made_for_administrators_alone_and_one_others_may_change_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows rights.");
        ReleaseFolderOnWindows();
    }

    [SupportedOSPlatform("windows")]
    private void ReleaseFolderOnWindows()
    {
        ReleaseZip.MakeReleaseFolder(Release);
        BundleAccess.WhoElseMayChange(new DirectoryInfo(Release).GetAccessControl()).ShouldBeNull();
        // Again, on the one it made.
        ReleaseZip.MakeReleaseFolder(Release);

        var inherits = Directory.CreateDirectory(Path.Combine(_root.FullName, "made-by-hand")).FullName;
        Should.Throw<InvalidOperationException>(() => ReleaseZip.MakeReleaseFolder(inherits)).Message.ShouldContain("takes rights from the folder above it");
        // This account's own temporary folder: this program may run from there, as from its Downloads.
        BundleAccess.OwnFolderProblem(_root.FullName).ShouldBeNull();
    }
}
