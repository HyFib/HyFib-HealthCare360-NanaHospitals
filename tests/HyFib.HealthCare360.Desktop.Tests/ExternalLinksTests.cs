using HyFib.HealthCare360.Desktop.Bridge;
using HyFib.HealthCare360.Desktop.Services;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// Review DK-6: a page could open any external site in the system browser with no question asked, kiosks included. Now
/// the person at the screen says yes first, and a kiosk opens none.
/// </summary>
public sealed class ExternalLinksTests
{
    private readonly List<string> _asked = [];
    private readonly List<Uri> _started = [];

    private bool Open(string url, bool kiosk, bool answer) =>
        ExternalLinks.Open(url, kiosk, question => { _asked.Add(question); return answer; }, _started.Add);

    [Fact]
    public void A_site_opens_only_once_the_person_says_yes()
    {
        Open("https://abdm.gov.in/help", kiosk: false, answer: false).ShouldBeFalse();
        _started.ShouldBeEmpty();
        _asked.ShouldHaveSingleItem().ShouldContain("https://abdm.gov.in/help");

        Open("https://abdm.gov.in/help", kiosk: false, answer: true).ShouldBeTrue();
        _started.ShouldHaveSingleItem().AbsoluteUri.ShouldBe("https://abdm.gov.in/help");
    }

    [Fact]
    public void Mail_and_phone_links_are_asked_about_too()
    {
        Open("mailto:lab@hospital.example", kiosk: false, answer: true).ShouldBeTrue();
        Open("tel:+914546000000", kiosk: false, answer: true).ShouldBeTrue();
        _asked[0].ShouldContain("lab@hospital.example");
        _asked[1].ShouldContain("+914546000000");
    }

    [Fact]
    public void The_question_shows_no_direction_or_control_characters()
    {
        // U+202E turns the text after it around, so "moc.live@" would read as "evil.com" backwards.
        Open("mailto:lab%E2%80%AE%0D@hospital.example", kiosk: false, answer: false);
        _asked.ShouldHaveSingleItem().ShouldContain("lab@hospital.example");
        _asked[0].ShouldNotContain("\u202E");
    }

    [Fact]
    public void Openable_refuses_at_once_what_may_not_open()
    {
        ExternalLinks.Openable("https://example.com/", kiosk: false).AbsoluteUri.ShouldBe("https://example.com/");
        Should.Throw<BridgeException>(() => ExternalLinks.Openable("https://example.com/", kiosk: true));
        Should.Throw<BridgeException>(() => ExternalLinks.Openable("file:///C:/x", kiosk: false));
    }

    [Fact]
    public void A_kiosk_opens_none()
    {
        Should.Throw<BridgeException>(() => Open("https://example.com/", kiosk: true, answer: true)).Code.ShouldBe("not_allowed");
        _asked.ShouldBeEmpty();
        _started.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("not a link")]
    public void Other_links_are_refused_without_asking(string url)
    {
        Should.Throw<BridgeException>(() => Open(url, kiosk: false, answer: true)).Code.ShouldBe("not_allowed");
        _asked.ShouldBeEmpty();
        _started.ShouldBeEmpty();
    }
}
