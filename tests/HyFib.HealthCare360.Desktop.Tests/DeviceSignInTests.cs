using System.IO;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Desktop.Bridge;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// Review DK-7: <c>device.info</c> handed the device secret to page script. Now the staff app sends only the device's id
/// with its sign-in, and HC360 Desktop adds the secret to that request on its way to the server.
/// </summary>
public sealed class DeviceSignInTests
{
    private static readonly Guid Device = Guid.Parse("6f1c2d3e-4b5a-4c6d-8e7f-90a1b2c3d4e5");
    private static readonly Uri Server = new("https://hc360-srv:7360/");

    private static byte[] Body(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public void The_sign_in_naming_this_workstation_gets_its_secret()
    {
        var signed = DeviceSignIn.WithSecret(
            Body($$"""{"userName":"asha","password":"pw","deviceId":"{{Device}}"}"""), Device, "the-secret");

        using var json = JsonDocument.Parse(signed.ShouldNotBeNull());
        json.RootElement.GetProperty("deviceSecret").GetString().ShouldBe("the-secret");
        json.RootElement.GetProperty("userName").GetString().ShouldBe("asha");
        json.RootElement.GetProperty("password").GetString().ShouldBe("pw");
        json.RootElement.GetProperty("deviceId").GetString().ShouldBe(Device.ToString());
    }

    [Fact]
    public void A_secret_the_page_sent_is_replaced_by_this_workstations()
    {
        var signed = DeviceSignIn.WithSecret(Body($$"""{"deviceId":"{{Device}}","deviceSecret":"guess"}"""), Device, "the-secret");
        using var json = JsonDocument.Parse(signed.ShouldNotBeNull());
        json.RootElement.GetProperty("deviceSecret").GetString().ShouldBe("the-secret");
    }

    [Theory]
    [InlineData("""{"userName":"asha","password":"pw"}""")]
    [InlineData("""{"deviceId":"00000000-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"deviceId":42}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""not json""")]
    public void Any_other_request_goes_as_it_is(string body) =>
        DeviceSignIn.WithSecret(Body(body), Device, "the-secret").ShouldBeNull();

    [Fact]
    public void A_workstation_not_enrolled_adds_nothing()
    {
        DeviceSignIn.WithSecret(Body($$"""{"deviceId":"{{Device}}"}"""), null, "the-secret").ShouldBeNull();
        DeviceSignIn.WithSecret(Body($$"""{"deviceId":"{{Device}}"}"""), Device, null).ShouldBeNull();
    }

    // Review: a key given twice made JsonObject throw ArgumentException, past the handler, to the crash dialog.
    [Fact]
    public void A_key_given_twice_goes_as_it_is() =>
        DeviceSignIn.WithSecret(Body($$"""{"deviceId":"{{Device}}","deviceId":"{{Device}}"}"""), Device, "the-secret").ShouldBeNull();

    [Fact]
    public void A_body_nested_too_deep_goes_as_it_is()
    {
        var deep = new string('[', 2000) + new string(']', 2000);
        DeviceSignIn.WithSecret(Body(deep), Device, "the-secret").ShouldBeNull();
        var deepObject = $$"""{"deviceId":"{{Device}}","x":{{deep}}}""";
        DeviceSignIn.WithSecret(Body(deepObject), Device, "the-secret").ShouldBeNull();
    }

    [Fact]
    public void Without_an_enrolment_the_body_is_not_read()
    {
        using var content = new MemoryStream(Body($$"""{"deviceId":"{{Device}}"}"""));
        DeviceSignIn.Rewrite(content, null, "the-secret").ShouldBeNull();
        DeviceSignIn.Rewrite(content, Device, "").ShouldBeNull();
        content.Position.ShouldBe(0, "the request keeps its body as the page sent it");
        DeviceSignIn.Rewrite(null, Device, "the-secret").ShouldBeNull();
    }

    [Fact]
    public void A_body_read_but_not_changed_is_given_back_whole()
    {
        var original = Body("""{"userName":"asha","password":"pw"}""");
        using var content = new MemoryStream(original);
        using var body = DeviceSignIn.Rewrite(content, Device, "the-secret").ShouldNotBeNull();
        using var copy = new MemoryStream();
        body.CopyTo(copy);
        copy.ToArray().ShouldBe(original);
    }

    [Fact]
    public void A_body_naming_this_workstation_is_given_back_with_the_secret()
    {
        using var content = new MemoryStream(Body($$"""{"deviceId":"{{Device}}"}"""));
        using var body = DeviceSignIn.Rewrite(content, Device, "the-secret").ShouldNotBeNull();
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("deviceSecret").GetString().ShouldBe("the-secret");
    }

    [Theory]
    [InlineData("POST", "https://hc360-srv:7360/api/v1/auth/login", true)]
    [InlineData("post", "https://HC360-SRV:7360/api/v1/auth/login", true)]
    [InlineData("GET", "https://hc360-srv:7360/api/v1/auth/login", false)]
    [InlineData("POST", "https://hc360-srv:7360/api/v1/auth/login?x=1", false)]
    [InlineData("POST", "https://hc360-srv:7360/api/v1/auth/refresh", false)]
    [InlineData("POST", "https://other:7360/api/v1/auth/login", false)]
    [InlineData("POST", "http://hc360-srv:7360/api/v1/auth/login", false)]
    public void Only_the_staff_apps_sign_in_at_the_server(string method, string url, bool signIn) =>
        DeviceSignIn.IsSignIn(method, new Uri(url), Server).ShouldBe(signIn);
}
