using HyFib.HealthCare360.Integrations.Common;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Integrations.WhatsApp;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.SharedKernel;
using NSubstitute;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-01: the <c>whatsapp-web</c> provider sends text, documents with their caption, and templates as the text HC360
/// rendered from them (WhatsApp Web has no templates); its trace keeps the masked number and sizes, never the text.
/// </summary>
public sealed class WhatsAppWebProviderTests
{
    private const string To = "+919876543210";

    private static readonly WhatsAppSettings Settings = new() { Enabled = true, Provider = ProviderKeys.WhatsAppWeb, MaxDocumentMegabytes = 1 };
    private static readonly WhatsAppSecrets Secrets = new();

    private readonly Tracing _tracing = new();
    private readonly List<WhatsAppWebOutgoing> _sent = [];
    private readonly IWhatsAppWebSession _session = Substitute.For<IWhatsAppWebSession>();
    private readonly WhatsAppWebProvider _provider;

    public WhatsAppWebProviderTests()
    {
        _session.IsRunningHere.Returns(true);
        _session.State.Returns(WhatsAppWebState.Linked);
        _session.SendAsync(Arg.Any<WhatsAppWebOutgoing>(), Arg.Any<WhatsAppWebSettings>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _sent.Add(call.Arg<WhatsAppWebOutgoing>());
            return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Sent, WhatsAppWebTick.Sent);
        });

        var ledger = Substitute.For<IWhatsAppWebLedger>();
        ledger.FindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((WhatsAppWebEntry?)null);
        ledger.UsageAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(new WhatsAppWebUsage(0, 0, null));
        ledger.AddAsync(Arg.Any<string>(), Arg.Any<WhatsAppWebOutgoing>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(call => new WhatsAppWebEntry(Guid.CreateVersion7(), call.Arg<string>(), WhatsAppWebSendState.Pending, "v1.protected", "fp", null, null));
        ledger.Fingerprint(Arg.Any<string>()).Returns("fp");

        var acknowledgements = Substitute.For<IWhatsAppWebAcknowledgements>();
        acknowledgements.CurrentAsync(Arg.Any<CancellationToken>()).Returns(new WhatsAppWebAcknowledgement
        {
            StatementVersion = WhatsAppWebRisk.StatementVersion,
            AcknowledgedByName = "Asha Rao",
            AcknowledgedAt = DateTimeOffset.UnixEpoch,
        });

        _provider = new WhatsAppWebProvider(new WhatsAppWebSender(_session, ledger, acknowledgements, TimeProvider.System), _tracing.Trace);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_template_goes_as_the_text_HC360_rendered_from_its_approved_template()
    {
        const string Text = "Dear Asha, your bill NHOB260000001 of Rs 1,250 is ready.";

        var result = await _provider.SendTemplateAsync(new WhatsAppTemplateMessage(To, "bill_ready", "en", [Text], "log-1"), Settings, Secrets, Ct);

        result.Success.ShouldBeTrue();
        _sent.ShouldHaveSingleItem().ShouldBe(new WhatsAppWebOutgoing(To, Text));
    }

    [Fact]
    public async Task The_administrator_s_test_template_sends_a_test_text_and_a_template_with_no_text_is_refused()
    {
        (await _provider.SendTemplateAsync(new WhatsAppTemplateMessage(To, "Hello_World", "en_US", [], "test-1"), Settings, Secrets, Ct)).Success.ShouldBeTrue();
        _sent.ShouldHaveSingleItem().Text.ShouldBe(WhatsAppWebProvider.TestText);

        var refused = await _provider.SendTemplateAsync(new WhatsAppTemplateMessage(To, "bill_ready", "en", [" ", ""], "log-2"), Settings, Secrets, Ct);

        (refused.Success, refused.Permanent, refused.Error).ShouldBe((false, false, "The template bill_ready has no text for WhatsApp Web to send."));
        _sent.Count.ShouldBe(1);
        _tracing.Entries.Last().ShouldSatisfyAllConditions(
            e => e.Operation.ShouldBe("send_template"),
            e => e.Success.ShouldBeFalse());
    }

    [Fact]
    public async Task A_template_with_a_document_header_goes_as_the_document_with_the_text_as_its_caption()
    {
        var header = new WhatsAppHeaderDocument("../reports/Lab report <final>.pdf", [1, 2, 3], "application/pdf");

        var result = await _provider.SendTemplateAsync(
            new WhatsAppTemplateMessage(To, "lab_report", "en", ["Your lab report is ready."], "log-3", HeaderDocument: header), Settings, Secrets, Ct);

        result.Success.ShouldBeTrue();
        var sent = _sent.ShouldHaveSingleItem();
        sent.Text.ShouldBe("Your lab report is ready.");
        var document = sent.Document.ShouldNotBeNull();
        (document.FileName, document.Content, document.ContentType).ShouldBe(("Lab report final.pdf", header.Content, "application/pdf"));
    }

    [Fact]
    public async Task Text_and_documents_go_as_they_are_and_an_empty_or_oversized_document_is_refused()
    {
        (await _provider.SendTextAsync(new WhatsAppTextMessage(To, "Your token is 42.", "log-4"), Settings, Secrets, Ct)).Success.ShouldBeTrue();
        (await _provider.SendDocumentAsync(new WhatsAppDocumentMessage(To, "receipt.pdf", [9], "application/pdf", "Your receipt", "log-5"), Settings, Secrets, Ct))
            .Success.ShouldBeTrue();

        var empty = await _provider.SendDocumentAsync(new WhatsAppDocumentMessage(To, "receipt.pdf", [], "application/pdf", null, "log-6"), Settings, Secrets, Ct);
        var oversized = await _provider.SendDocumentAsync(
            new WhatsAppDocumentMessage(To, "scan.pdf", new byte[(1024 * 1024) + 1], "application/pdf", null, "log-7"), Settings, Secrets, Ct);

        _sent.Select(m => (m.Text, m.Document?.FileName)).ShouldBe([("Your token is 42.", null), ("Your receipt", "receipt.pdf")]);
        (empty.Success, empty.Error).ShouldBe((false, "The document is empty."));
        (oversized.Success, oversized.Error).ShouldBe((false, "The document is larger than the configured WhatsApp limit."));
    }

    [Fact]
    public async Task The_trace_keeps_the_masked_number_and_sizes_never_the_text()
    {
        const string Text = "Asha Rao, your HbA1c result is 9.1%.";

        await _provider.SendTextAsync(new WhatsAppTextMessage(To, Text, "log-8"), Settings, Secrets, Ct);

        var entry = _tracing.Entries.ShouldHaveSingleItem();
        (entry.Provider, entry.Operation, entry.Success, entry.Reference).ShouldBe((ProviderKeys.WhatsAppWeb, "send_text", true, "log-8"));
        entry.Request.ShouldNotBeNull().ShouldContain(Phone.Mask(To));
        _tracing.AllText.ShouldNotContain("Asha");
        _tracing.AllText.ShouldNotContain("9876543210");
    }

    [Fact]
    public async Task A_message_waiting_its_turn_is_not_traced_until_it_goes()
    {
        var ledger = Substitute.For<IWhatsAppWebLedger>();
        ledger.FindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((WhatsAppWebEntry?)null);
        ledger.UsageAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new WhatsAppWebUsage(1, 0, DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1)));
        var acknowledgements = Substitute.For<IWhatsAppWebAcknowledgements>();
        acknowledgements.CurrentAsync(Arg.Any<CancellationToken>()).Returns(new WhatsAppWebAcknowledgement { StatementVersion = WhatsAppWebRisk.StatementVersion });
        var provider = new WhatsAppWebProvider(new WhatsAppWebSender(_session, ledger, acknowledgements, TimeProvider.System), _tracing.Trace);

        var result = await provider.SendTextAsync(new WhatsAppTextMessage(To, "Your token is 42.", "log-9"), Settings, Secrets, Ct);

        // The pace's wait reaches the outbox as the provider's, untouched by the provider in between.
        (result.Success, result.ProviderUnreachable, result.PausesProvider).ShouldBe((false, false, true));
        result.RetryAfter.ShouldNotBeNull().ShouldBeGreaterThan(TimeSpan.FromSeconds(50));
        _tracing.Entries.ShouldBeEmpty();
        _sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\reports\x-ray 2026_12.pdf", "x-ray 2026_12.pdf")]
    [InlineData(".bashrc", "bashrc")]
    [InlineData("rep\u0000ort|<>.pdf", "report.pdf")]
    [InlineData("   ", "document.pdf")]
    [InlineData("../", "document.pdf")]
    public void A_document_s_name_is_cleaned_before_the_browser_attaches_it(string name, string expected) =>
        WhatsAppWebProvider.SafeFileName(name).ShouldBe(expected);

    [Fact]
    public void A_long_document_name_is_cut_short_and_keeps_its_extension()
    {
        var name = WhatsAppWebProvider.SafeFileName(new string('a', 300) + ".pdf");

        (name.Length, name[^4..]).ShouldBe((120, ".pdf"));
    }
}
