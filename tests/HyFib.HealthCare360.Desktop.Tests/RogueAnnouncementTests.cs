using System.Net;
using HyFib.HealthCare360.Desktop.Services;
using HyFib.HealthCare360.WindowsInterop.Discovery;
using Makaretu.Dns;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// Review DK-4: anyone on the network may announce an HC360 server, and an announced host that makes no address threw
/// UriFormatException, which broke the search for the server's other addresses (an error every minute). Such a host is
/// left out; the other servers found are still tried.
/// </summary>
public sealed class RogueAnnouncementTests
{
    private static readonly string Fingerprint = new('A', 64);

    [Theory]
    [InlineData("HC360-SRV", true)]
    [InlineData("hc360-srv.hospital.local", true)]
    [InlineData("192.168.1.20", true)]
    [InlineData("evil:1/x", false)]
    [InlineData("evil host", false)]
    [InlineData("evil/..", false)]
    [InlineData("[::1]", false)]
    [InlineData("evil@hc360-srv", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_machine_name_or_address_is_a_host(string? host, bool valid) =>
        ServerAdvertisement.IsHostName(host).ShouldBe(valid);

    [Fact]
    public void A_txt_host_that_is_no_host_is_not_read() =>
        ServerAdvertisement.Read(["host=evil:1/x", $"fp={Fingerprint}"]).HostName.ShouldBeNull();

    [Fact]
    public void An_announcement_whose_host_makes_no_address_is_left_out_and_the_others_are_kept()
    {
        var rogue = new DomainName("rogue._hc360._tcp.local");
        var hospital = new DomainName("HC360-HC360-SRV._hc360._tcp.local");
        var rogueTxt = new TXTRecord { Name = rogue };
        rogueTxt.Strings.AddRange([$"fp={Fingerprint}"]);
        var hospitalTxt = new TXTRecord { Name = hospital };
        hospitalTxt.Strings.AddRange([$"fp={Fingerprint}", "host=HC360-SRV"]);
        var records = new List<ResourceRecord>
        {
            // No TXT host, and an SRV target that is no machine name either.
            new SRVRecord { Name = rogue, Target = new DomainName("evil host.local"), Port = 7360 },
            rogueTxt,
            new SRVRecord { Name = hospital, Target = new DomainName("HC360-SRV.local"), Port = 7360 },
            hospitalTxt,
        };

        var servers = ServerDiscovery.Assemble(records);

        servers.ShouldHaveSingleItem().HostName.ShouldBe("HC360-SRV");
    }

    [Fact]
    public void A_server_whose_host_makes_no_address_gives_only_its_addresses()
    {
        var rogue = new DiscoveredServer("rogue._hc360._tcp.local", "evil:1/x", 7360, [IPAddress.Parse("192.168.1.66")], "1.0", "XX", Fingerprint);
        var hospital = new DiscoveredServer("NH._hc360._tcp.local", "HC360-SRV2", 7360, [IPAddress.Parse("192.168.1.20")], "1.0", "NH", Fingerprint);

        rogue.CandidateUris().Select(u => u.AbsoluteUri).ShouldBe(["https://192.168.1.66:7360/"]);

        var candidates = ServerFallback.Candidates(new Uri("https://hc360-srv:7360/"), [], null, [rogue, hospital], [Fingerprint]);
        candidates.Select(c => c.AbsoluteUri).ShouldContain("https://hc360-srv2:7360/");
    }
}
