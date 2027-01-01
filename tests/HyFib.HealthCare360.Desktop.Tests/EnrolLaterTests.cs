using System.IO;
using System.Security.Cryptography.X509Certificates;
using HyFib.HealthCare360.Desktop.Services;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// Enrolling this computer after setup (SRS DED-05). Setup's "Skip for now" used to be the last word: HC360 Desktop asked for
/// a code only while no server was configured, so the Windows account could never be enrolled, and administration
/// (SRS SEC-08) never opened there, short of deleting the settings file.
/// </summary>
public sealed class EnrolLaterTests : IDisposable
{
    private static readonly Guid Device = Guid.Parse("6f1c2d3e-4b5a-4c6d-8e7f-90a1b2c3d4e5");
    private static readonly Guid Another = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-enrol-" + Guid.NewGuid().ToString("N"));

    // The server's private CA, and another server's.
    private readonly X509Certificate2 _ca = ServerTrustTests.CreateCa("CN=HC360 CA");
    private readonly X509Certificate2 _anotherCa = ServerTrustTests.CreateCa("CN=HC360 CA");

    public EnrolLaterTests() => Directory.CreateDirectory(_root);

    private string SettingsPath => Path.Combine(_root, "settings.json");

    public void Dispose()
    {
        _ca.Dispose();
        _anotherCa.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private DesktopSettings Load() => DesktopSettings.Load(SettingsPath, Path.Combine(_root, "no-policy.json"), File.ReadAllBytes);

    /// <summary>An account set up with "Skip for now", as HC360 Desktop opens it again.</summary>
    private DesktopSettings Skipped()
    {
        var setup = new DesktopSettings { ServerUrl = "https://hc360-srv:7360/" };
        Pin(setup, _ca);
        setup.Save(SettingsPath);
        var settings = Load();
        settings.IsConfigured.ShouldBeTrue("so its start does not ask for a code again");
        settings.IsEnrolled.ShouldBeFalse();
        return settings;
    }

    private static void Pin(DesktopSettings settings, X509Certificate2 ca) =>
        (settings.CaCertificatePem, settings.CaFingerprint) = (ca.ExportCertificatePem(), ServerTrust.ComputeFingerprint(ca));

    [Fact]
    public void An_account_that_skipped_it_is_enrolled_later_and_stays_so()
    {
        var settings = Skipped();

        settings.Enrol(Device, "the-secret", "PC-1 (asha)", () => settings.Save(SettingsPath));

        settings.IsEnrolled.ShouldBeTrue("the sign-in that follows, in the same HC360 Desktop, names the device");
        var reopened = Load();
        (reopened.DeviceId, reopened.DeviceSecret, reopened.DeviceName).ShouldBe(((Guid?)Device, "the-secret", "PC-1 (asha)"));
        reopened.ServerUrl.ShouldBe("https://hc360-srv:7360/", "the server stays as set up");
        reopened.CaFingerprint.ShouldBe(ServerTrust.ComputeFingerprint(_ca));
        File.ReadAllText(SettingsPath).ShouldNotContain("the-secret");
    }

    [Fact]
    public void An_enrolment_that_cannot_be_saved_leaves_the_account_as_it_was()
    {
        var settings = Skipped();

        Should.Throw<IOException>(() => settings.Enrol(Device, "the-secret", "PC-1", () => throw new IOException("disk full")));

        (settings.DeviceId, settings.DeviceName, settings.IsEnrolled).ShouldBe((null, null, false));
    }

    // The settings came from another Windows account or computer: the device's id is there, its secret cannot be used.
    [Fact]
    public void A_secret_Windows_cannot_decrypt_is_no_enrolment_so_a_code_is_asked_for()
    {
        var settings = Skipped();
        settings.DeviceId = Device;
        settings.ProtectedDeviceSecret = Convert.ToBase64String(new byte[64]);

        settings.IsEnrolled.ShouldBeFalse();
        DeviceEnrolment.Next(settings.IsEnrolled, server: null).ShouldBe(EnrolmentStep.AskForCode);
    }

    // One Windows account signed in at two terminals of a computer that serves several: two HC360 Desktops, one settings file.
    [Fact]
    public void HC360_Desktop_in_another_session_of_the_account_keeps_the_enrolment_when_it_saves()
    {
        var here = Skipped();
        var atAnotherTerminal = Load();
        here.Enrol(Device, "the-secret", "PC-1", () => here.Save(SettingsPath));

        atAnotherTerminal.RememberServer(new Uri("https://192.168.1.20:7360/"));
        atAnotherTerminal.Save(SettingsPath);

        var reopened = Load();
        (reopened.DeviceId, reopened.DeviceSecret).ShouldBe(((Guid?)Device, "the-secret"));
        reopened.ServerAddresses.ShouldHaveSingleItem().ShouldBe("https://192.168.1.20:7360/", "what it saved is saved");
        atAnotherTerminal.IsEnrolled.ShouldBeTrue("its next sign-in names the device too");
    }

    [Fact]
    public void HC360_Desktop_in_another_session_of_the_account_sees_the_enrolment_before_it_asks_for_a_second_code()
    {
        var here = Skipped();
        var atAnotherTerminal = Load();
        here.Enrol(Device, "the-secret", "PC-1", () => here.Save(SettingsPath));

        atAnotherTerminal.TakeSavedEnrolment(SettingsPath);

        (atAnotherTerminal.DeviceId, atAnotherTerminal.DeviceSecret).ShouldBe(((Guid?)Device, "the-secret"));
    }

    [Fact]
    public void A_new_enrolment_takes_the_place_of_the_one_in_the_file()
    {
        var settings = Skipped();
        settings.Enrol(Device, "revoked", "PC-1", () => settings.Save(SettingsPath));

        settings.Enrol(Another, "the-new-secret", "PC-1", () => settings.Save(SettingsPath));

        var reopened = Load();
        (reopened.DeviceId, reopened.DeviceSecret).ShouldBe(((Guid?)Another, "the-new-secret"));
    }

    // Setup in one session chose another server and enrolled there, while another session still uses the first: the second server's
    // device secret must not reach the first, nor be saved beside its address.
    [Fact]
    public void An_enrolment_at_another_server_is_not_taken()
    {
        var here = Skipped();
        here.Enrol(Device, "the-secret", "PC-1", () => here.Save(SettingsPath));
        var setUpAgain = Load();
        setUpAgain.ServerUrl = "https://another-srv:7360/";
        Pin(setUpAgain, _anotherCa);
        setUpAgain.Enrol(Another, "the-other-servers-secret", "PC-1", () => setUpAgain.Save(SettingsPath));

        here.TakeSavedEnrolment(SettingsPath);
        here.Save(SettingsPath);

        (here.DeviceId, here.DeviceSecret).ShouldBe(((Guid?)Device, "the-secret"));
        var reopened = Load();
        (reopened.ServerUrl, reopened.DeviceSecret).ShouldBe(("https://hc360-srv:7360/", "the-secret"), "the server and its own enrolment");
    }

    // One session followed the server to its next CA before the other did (CA-ROLLOVER.md): still one server.
    [Fact]
    public void An_enrolment_is_taken_while_the_servers_CA_is_rolled_over()
    {
        var here = Skipped();
        var aStepAhead = Load();
        aStepAhead.PreviousCaCertificatePem = _ca.ExportCertificatePem();
        Pin(aStepAhead, _anotherCa);
        aStepAhead.Enrol(Device, "the-secret", "PC-1", () => aStepAhead.Save(SettingsPath));

        here.TakeSavedEnrolment(SettingsPath);

        (here.DeviceId, here.DeviceSecret).ShouldBe(((Guid?)Device, "the-secret"));
    }

    // An enrolment belongs to one server: setup forgets it when it changes the server, and the file must not bring it back.
    [Fact]
    public void Setting_up_another_server_without_a_code_forgets_the_enrolment()
    {
        var settings = Skipped();
        settings.Enrol(Device, "the-secret", "PC-1", () => settings.Save(SettingsPath));

        settings.ForgetEnrolment();
        Pin(settings, _anotherCa);
        settings.Save(SettingsPath);

        var reopened = Load();
        (reopened.DeviceId, reopened.ProtectedDeviceSecret).ShouldBe((null, null));
    }

    // The step is internal to the app, so the theory names it.
    [Theory]
    [InlineData(false, null, nameof(EnrolmentStep.AskForCode))]
    [InlineData(true, nameof(HeartbeatOutcome.Revoked), nameof(EnrolmentStep.AskForCode))]
    [InlineData(true, nameof(HeartbeatOutcome.Ok), nameof(EnrolmentStep.AlreadyEnrolled))]
    [InlineData(true, nameof(HeartbeatOutcome.Unreachable), nameof(EnrolmentStep.ServerUnreachable))]
    public void Asks_for_a_code_at_once_only_when_the_account_has_no_enrolment_the_server_accepts(bool enrolled, string? server, string expected) =>
        DeviceEnrolment.Next(enrolled, server is null ? null : Enum.Parse<HeartbeatOutcome>(server)).ToString().ShouldBe(expected);

    [Theory]
    [InlineData("ABCD-1234", "OPD Reception 2", true)]
    [InlineData("ABCD1234", "OPD Reception 2", true)]
    [InlineData("", "OPD Reception 2", false)]
    [InlineData("ABCD-123", "OPD Reception 2", false)]
    [InlineData("ABCD-1234", "", false)]
    public void Checks_what_was_typed_before_the_server_is_asked(string code, string name, bool right) =>
        (DeviceEnrolment.Problem(code, name) is null).ShouldBe(right);

    [Fact]
    public void The_name_offered_tells_the_accounts_of_one_computer_apart()
    {
        DeviceEnrolment.SuggestedName("PC-1", "asha").ShouldBe("PC-1 (asha)");
        var longest = DeviceEnrolment.SuggestedName("PC-1", new string('a', 200));
        DeviceEnrolment.Problem("ABCD-1234", longest).ShouldBeNull();
        DeviceEnrolment.Problem("ABCD-1234", longest + "a").ShouldNotBeNull();
    }
}
