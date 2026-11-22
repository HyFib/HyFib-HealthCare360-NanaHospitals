using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// <c>local: true</c> on <c>ai.openai</c> lifts the processing agreement, the open-patient rule and the confidential-patient
/// rule, so it is accepted only for an address inside the hospital: a loopback or private IP address, or a local name.
/// </summary>
public sealed class LocalAiServerTests
{
    [Theory]
    [InlineData("https://127.0.0.1/v1")]
    [InlineData("http://127.4.5.6:8000/v1")]
    [InlineData("https://[::1]:8443/v1")]
    [InlineData("https://10.0.0.7/v1")]
    [InlineData("https://172.16.0.1/v1")]
    [InlineData("https://172.31.255.254/v1")]
    [InlineData("https://192.168.1.20:9000/v1")]
    [InlineData("https://[fc00::5]/v1")]
    [InlineData("https://[fd12:3456::1]/v1")]
    [InlineData("https://[::ffff:10.1.2.3]/v1")]
    [InlineData("http://localhost:11434/v1")]
    [InlineData("https://llm/v1")]
    [InlineData("https://llm.hospital.lan/v1")]
    [InlineData("https://gpu.nana.local/v1")]
    [InlineData("https://models.corp.INTERNAL/v1")]
    [InlineData("https://gpu.nana.local./v1")]
    public void An_address_inside_the_hospital_is_local(string address) => LocalAiServer.IsLocalAddress(address).ShouldBeTrue();

    [Theory]
    [InlineData("https://myhospital.openai.azure.com/openai/v1")]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("https://203.0.113.9/v1")]
    [InlineData("https://172.32.0.1/v1")]
    [InlineData("https://172.15.0.1/v1")]
    [InlineData("https://192.169.1.1/v1")]
    [InlineData("https://11.0.0.1/v1")]
    [InlineData("https://[2001:db8::1]/v1")]
    [InlineData("https://[fe80::1]/v1")]
    [InlineData("https://local.example.com/v1")]
    [InlineData("https://lan.example.com/v1")]
    [InlineData("https://evil.com/.lan")]
    [InlineData("not an address")]
    [InlineData("")]
    [InlineData(null)]
    public void Any_other_address_is_a_cloud_service(string? address) => LocalAiServer.IsLocalAddress(address).ShouldBeFalse();

    [Fact]
    public void Declaring_a_public_server_local_is_refused_with_a_message_that_says_why()
    {
        var problem = LocalAiServer.Problem("ai.openai", JsonNode.Parse("""{"baseUrl":"https://x.openai.azure.com/v1","model":"gpt","local":true}"""));

        problem.ShouldNotBeNull().ShouldContain("hospital's own network");
        problem.ShouldContain("Azure OpenAI");
    }

    [Theory]
    [InlineData("""{"baseUrl":"https://llm.hospital.lan/v1","model":"m","local":true}""")]
    [InlineData("""{"baseUrl":"https://x.openai.azure.com/v1","model":"gpt","local":false}""")]
    [InlineData("""{"baseUrl":"https://x.openai.azure.com/v1","model":"gpt"}""")]
    [InlineData("""{"model":"gpt"}""")]
    [InlineData("""{"BaseUrl":"https://10.1.1.1/v1","Model":"m","Local":true}""")]
    public void A_cloud_server_not_declared_local_and_a_local_one_are_accepted(string json) =>
        LocalAiServer.Problem("ai.openai", JsonNode.Parse(json)).ShouldBeNull();

    [Theory]
    [InlineData("""{"baseUrl":"https://llm.hospital.lan/v1","local":true}""")]
    [InlineData("""{"baseUrl":"https://llm.hospital.lan/v1","model":"  ","local":true}""")]
    [InlineData("""{"BaseUrl":"https://10.1.1.1/v1","Local":true}""")]
    [InlineData("""{"baseUrl":"https://llm.hospital.lan/v1","model":"two words","local":true}""")]
    [InlineData("""{"baseUrl":"https://llm.hospital.lan/v1","model":"-starts-with-a-dash","local":true}""")]
    public void A_local_server_that_names_no_model_is_refused(string json) =>
        LocalAiServer.Problem("ai.openai", JsonNode.Parse(json)).ShouldNotBeNull().ShouldContain("model name");

    [Theory]
    [InlineData("""{"local":true}""")]
    [InlineData("""{"baseUrl":"","local":true}""")]
    [InlineData("""{"baseUrl":"https://api.openai.com/v1","local":"true"}""")]
    [InlineData("""{"BaseUrl":"https://api.openai.com/v1","Local":true}""")]
    public void A_local_flag_without_a_local_address_is_refused_however_it_is_written(string json) =>
        LocalAiServer.Problem("ai.openai", JsonNode.Parse(json)).ShouldNotBeNull();

    [Theory]
    [InlineData("llama3.1:8b-instruct", true)]
    [InlineData("meta-llama/Llama-3.1-8B-Instruct", true)]
    [InlineData("gpt_4o", true)]
    [InlineData(" local-model ", true)]
    [InlineData("two words", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_model_name_is_judged_as_the_ai_module_reads_it(string? model, bool valid) =>
        LocalAiServer.IsModelName(model).ShouldBe(valid);

    [Fact]
    public void Other_settings_and_clearing_the_setting_are_not_judged()
    {
        LocalAiServer.Problem("ai.speech", JsonNode.Parse("""{"baseUrl":"https://api.openai.com/v1","local":true}""")).ShouldBeNull();
        LocalAiServer.Problem("ai.openai", null).ShouldBeNull();
        LocalAiServer.Problem("ai.openai", JsonValue.Create("text")).ShouldBeNull();
    }
}
