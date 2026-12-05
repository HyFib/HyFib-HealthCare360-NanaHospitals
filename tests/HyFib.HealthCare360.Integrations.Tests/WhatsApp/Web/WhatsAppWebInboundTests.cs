using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.WhatsApp;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Security;
using NSubstitute;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-07: STOP and START found in WhatsApp Web's unread chats become the inbound messages the Cloud API's webhook
/// would have stored, with the sender's number and the keyword only, so the existing opt-out policy acts on them.
/// </summary>
public sealed class WhatsAppWebInboundTests
{
    private const string Pattern = @"^(?:true|false)_(\d{8,15})@c\.us";

    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly IFieldProtector _protector = Substitute.For<IFieldProtector>();

    public WhatsAppWebInboundTests() =>
        _protector.FixedBlindIndex(Arg.Any<string>()).Returns(call => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(call.Arg<string>()))));

    [Fact]
    public void Every_keyword_looked_for_is_one_the_opt_out_policy_acts_on()
    {
        WhatsAppWebKeywords.All.ShouldAllBe(keyword => WhatsAppWebhookParser.Classify(keyword) != WhatsAppKeyword.None);
        WhatsAppWebKeywords.All.Where(k => WhatsAppWebhookParser.Classify(k) == WhatsAppKeyword.OptOut).ShouldContain("STOP");
        WhatsAppWebKeywords.All.Where(k => WhatsAppWebhookParser.Classify(k) == WhatsAppKeyword.OptIn).ShouldContain("START");
    }

    [Theory]
    [InlineData("+91 98123 45678", null, "+919812345678")]
    [InlineData("+91-98123-45678", "false_919800000000@c.us_X", "+919812345678")]
    [InlineData("Ravi Kumar", "false_919812345678@c.us_3EB0C0FFEE", "+919812345678")]
    [InlineData("Ravi Kumar", "true_14155550123@c.us_3EB0", "+14155550123")]
    [InlineData("Ravi Kumar", "false_ABCDEF123456@lid_3EB0", null)]
    [InlineData("Ravi Kumar", null, null)]
    [InlineData("Ward 7 (2)", "something else", null)]
    public void The_sender_s_number_comes_from_the_chat_s_name_or_else_the_message_s_id(string title, string? messageId, string? expected) =>
        WhatsAppWebSession.SenderOf(title, messageId, Pattern).ShouldBe(expected);

    [Fact]
    public void A_broken_pattern_finds_no_number_rather_than_failing() =>
        WhatsAppWebSession.SenderOf("Ravi Kumar", "false_919812345678@c.us_X", "([unclosed").ShouldBeNull();

    [Fact]
    public void A_keyword_becomes_an_inbound_text_with_the_number_and_the_keyword_only()
    {
        var (messages, unreadable) = WhatsAppWebHost.InboundOf(
            [
                new WhatsAppWebKeywordMessage("+919812345678", "STOP", "false_919812345678@c.us_3EB0A1"),
                new WhatsAppWebKeywordMessage(null, "UNSUBSCRIBE", "false_ABCDEF123456@lid_3EB0A5"),
                new WhatsAppWebKeywordMessage("+919811122233", "START", null),
            ],
            _protector,
            Now);

        unreadable.ShouldBe(1);
        messages.Select(m => (m.From, m.Type, m.Text, m.ProfileName, m.SentAt)).ShouldBe(
            [("919812345678", "text", "STOP", null, Now), ("919811122233", "text", "START", null, Now)]);
        messages.ShouldAllBe(m => m.ProviderMessageId.StartsWith("waweb-in-") && m.ProviderMessageId.Length == 49);
        string.Join("|", messages.Select(m => m.ProviderMessageId)).ShouldNotContain("3EB0A1", Case.Insensitive);
    }

    [Fact]
    public void The_same_message_found_twice_has_one_id_and_a_second_STOP_after_a_START_has_its_own()
    {
        WhatsAppWebKeywordMessage Stop(string? id) => new("+919812345678", "STOP", id);

        var first = Id(Stop("false_919812345678@c.us_3EB0A1"));
        Id(Stop("false_919812345678@c.us_3EB0A1")).ShouldBe(first);
        Id(Stop("false_919812345678@c.us_3EB0B7")).ShouldNotBe(first);

        // Without the message's id, one STOP a day from a number counts once.
        Id(Stop(null)).ShouldBe(Id(Stop(null)));
        Id(Stop(null), Now + TimeSpan.FromDays(1)).ShouldNotBe(Id(Stop(null)));
    }

    private string Id(WhatsAppWebKeywordMessage message, DateTimeOffset? at = null) =>
        WhatsAppWebHost.InboundOf([message], _protector, at ?? Now).Messages.ShouldHaveSingleItem().ProviderMessageId;
}
