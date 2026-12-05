using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-03 to WAW-05: one message through WhatsApp Web as close to exactly once as a browser allows. The ledger, by
/// the caller's reference, says what is known; a try that finds an earlier one cut short mid-send looks in the chat before
/// sending again; the caps and the pacing decide when; and the answer tells the outbox what to do next.
/// </summary>
public sealed class WhatsAppWebSenderTests
{
    private const string Phone = "+919876543210";
    private const string Reference = "0193a7d2b8c84d3e9f1a2b3c4d5e6f70";

    private static readonly DateTimeOffset Now = new(2026, 12, 5, 4, 30, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(Now);
    private readonly FakeLedger _ledger = new();
    private readonly FakeSession _session;
    private readonly FakeAcknowledgements _acknowledgements = new();

    public WhatsAppWebSenderTests() => _session = new FakeSession(_ledger);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WhatsAppWebOutgoing Text => new(Phone, "Your bill NHOB260000001 is ready.");

    private WhatsAppWebSender Sender => new(_session, _ledger, _acknowledgements, _clock);

    [Fact]
    public async Task A_message_is_recorded_before_the_browser_touches_it_and_marked_sent_when_its_tick_shows()
    {
        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        result.Success.ShouldBeTrue();
        var row = _ledger.Rows.ShouldHaveSingleItem();
        result.ProviderMessageId.ShouldBe(WhatsAppWebLedger.ProviderMessageIdOf(row.Id));
        (row.State, row.Attempts, row.SentAt).ShouldBe((WhatsAppWebSendState.Sent, 1, Now));
        _ledger.StateWhenSent.ShouldBe([WhatsAppWebSendState.Sending], "the browser sends only what the ledger says may have gone");
        row.NextSendAfter.ShouldNotBeNull().ShouldBeInRange(Now + TimeSpan.FromSeconds(30), Now + TimeSpan.FromSeconds(60));
        _session.Sent.ShouldHaveSingleItem().ShouldBe(Text);
    }

    [Fact]
    public async Task A_message_already_sent_is_never_sent_again_whatever_the_outbox_lost()
    {
        await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);
        _clock.Advance(TimeSpan.FromMinutes(5));

        var again = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        again.Success.ShouldBeTrue();
        again.ProviderMessageId.ShouldBe(WhatsAppWebLedger.ProviderMessageIdOf(_ledger.Rows.Single().Id));
        _session.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_try_cut_short_mid_send_that_reached_the_chat_is_not_sent_again()
    {
        var row = _ledger.Seed(Reference, Text, WhatsAppWebSendState.Sending);
        _session.Chat = [new WhatsAppWebBubble("Your bill NHOB260000001 is ready.", "Your bill NHOB260000001 is ready.\n10:00", WhatsAppWebTick.Delivered)];

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        result.Success.ShouldBeTrue();
        _session.Sent.ShouldBeEmpty();
        _session.Looked.ShouldBe([Phone]);
        (row.State, row.DeliveredAt).ShouldBe((WhatsAppWebSendState.Sent, Now));
    }

    [Fact]
    public async Task A_try_cut_short_before_the_message_reached_the_chat_sends_it()
    {
        var row = _ledger.Seed(Reference, Text, WhatsAppWebSendState.Sending);
        _session.Chat = [new WhatsAppWebBubble("An older message.", "An older message.\n09:00", WhatsAppWebTick.Read)];

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        result.Success.ShouldBeTrue();
        _session.Sent.ShouldHaveSingleItem();
        (row.State, row.Attempts).ShouldBe((WhatsAppWebSendState.Sent, 1));
    }

    [Fact]
    public async Task A_chat_that_cannot_be_opened_to_check_leaves_the_message_for_later_unsent()
    {
        _ledger.Seed(Reference, Text, WhatsAppWebSendState.Sending);
        _session.Chat = null;

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.ProviderUnreachable).ShouldBe((false, true));
        _session.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_number_not_on_whatsapp_is_refused_for_good_and_stays_refused()
    {
        _session.Next = new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotOnWhatsApp, Detail: WhatsAppWebSession.NotOnWhatsApp);

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);
        var again = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.Permanent, result.Error).ShouldBe((false, true, "The number is not on WhatsApp."));
        (again.Permanent, again.Error).ShouldBe((true, "The number is not on WhatsApp."));
        _ledger.Rows.Single().State.ShouldBe(WhatsAppWebSendState.Failed);
        _session.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_send_whatsapp_did_not_confirm_stays_sending_so_the_next_try_looks_first()
    {
        _session.Next = new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Uncertain, Detail: "Not shown as sent in time.");

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.ProviderUnreachable, result.Permanent).ShouldBe((false, true, false));
        _ledger.Rows.Single().State.ShouldBe(WhatsAppWebSendState.Sending);

        // The next try finds it in the chat.
        _session.Next = null;
        _session.Chat = [new WhatsAppWebBubble("Your bill NHOB260000001 is ready.", string.Empty, WhatsAppWebTick.Sent)];
        _clock.Advance(TimeSpan.FromMinutes(2));
        (await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct)).Success.ShouldBeTrue();
        _session.Sent.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(nameof(WhatsAppWebSendStatus.NotSent))]
    [InlineData(nameof(WhatsAppWebSendStatus.Busy))]
    [InlineData(nameof(WhatsAppWebSendStatus.NotLinked))]
    public async Task A_send_that_failed_before_anything_went_is_safe_to_try_again(string status)
    {
        _session.Next = new WhatsAppWebSendOutcome(Enum.Parse<WhatsAppWebSendStatus>(status), Detail: "Not now.");

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.ProviderUnreachable, result.Error).ShouldBe((false, true, "Not now."));
        (_ledger.Rows.Single().State, _ledger.Rows.Single().Error).ShouldBe((WhatsAppWebSendState.Pending, "Not now."));
    }

    [Fact]
    public async Task A_send_cut_short_by_the_outbox_s_time_running_out_stays_sending()
    {
        _session.Hang = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Should.ThrowAsync<OperationCanceledException>(() => Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), timeout.Token));

        _ledger.Rows.Single().ShouldSatisfyAllConditions(
            r => r.State.ShouldBe(WhatsAppWebSendState.Sending),
            r => r.Error.ShouldNotBeNull().ShouldContain("checks the chat first"));
    }

    [Fact]
    public async Task Nothing_is_sent_until_an_administrator_has_acknowledged_the_risks()
    {
        _acknowledgements.Current = null;

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.Error).ShouldBe((false, WhatsAppWebSender.NotAcknowledged));
        _ledger.Rows.ShouldBeEmpty();
        _session.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_session_that_does_not_run_here_or_is_not_linked_leaves_the_message_waiting()
    {
        _session.RunningHere = false;
        var away = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);
        (away.ProviderUnreachable, away.Error).ShouldBe((true, WhatsAppWebSender.NotHere));

        _session.Detail = "WhatsApp Web is not the provider of the WhatsApp settings for all facilities.";
        (await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct)).Error.ShouldBe(_session.Detail);

        _session.RunningHere = true;
        _session.State = WhatsAppWebState.NeedsQr;
        var unlinked = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);
        (unlinked.ProviderUnreachable, unlinked.Error).ShouldBe((true, "WhatsApp Web is not linked: an administrator must scan its QR code."));

        _ledger.Rows.ShouldBeEmpty();
        _session.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_message_whose_turn_is_far_off_goes_back_to_the_outbox_which_holds_the_provider_until_then()
    {
        _ledger.NextSendAfter = Now + TimeSpan.FromSeconds(40);

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        // The pace is the provider's: the outbox holds all its messages until then, and this one keeps its place.
        (result.Success, result.ProviderUnreachable, result.PausesProvider, result.RetryAfter).ShouldBe((false, false, true, TimeSpan.FromSeconds(40)));
        _ledger.Rows.ShouldBeEmpty("nothing is recorded for a message that only waits");
    }

    [Fact]
    public async Task A_message_whose_turn_is_a_moment_away_waits_for_it_and_goes()
    {
        _ledger.NextSendAfter = Now + TimeSpan.FromMilliseconds(50);

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        result.Success.ShouldBeTrue();
    }

    [Fact]
    public async Task The_day_s_cap_holds_all_the_provider_s_messages_until_tomorrow_without_counting_as_no_answer()
    {
        _ledger.SentToday = 3;

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings { DailyCap = 3 }, Ct);

        (result.Success, result.ProviderUnreachable, result.PausesProvider).ShouldBe((false, false, true));
        result.RetryAfter.ShouldNotBeNull().ShouldBeGreaterThan(TimeSpan.FromHours(13));
        result.Error.ShouldBe("WhatsApp Web has sent its 3 messages for today; the rest go tomorrow.");
    }

    [Fact]
    public async Task One_number_s_cap_holds_its_message_without_holding_up_the_others()
    {
        _ledger.SentToRecipientToday = 5;

        var result = await Sender.SendAsync(Text, Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.ProviderUnreachable, result.PausesProvider).ShouldBe((false, false, false));
        result.RetryAfter.ShouldNotBeNull();
    }

    [Fact]
    public async Task There_must_be_something_to_send()
    {
        var result = await Sender.SendAsync(new WhatsAppWebOutgoing(Phone, " *_ "), Reference, new WhatsAppWebSettings(), Ct);

        (result.Success, result.Error).ShouldBe((false, "There is nothing to send."));
    }

    [Fact]
    public void A_document_is_found_again_by_its_caption_or_else_its_file_name()
    {
        var pdf = new WhatsAppWebAttachment("lab-report.pdf", [1, 2, 3], "application/pdf");

        new WhatsAppWebOutgoing(Phone, "Your *report*", pdf).Identity.ShouldBe("Your report");
        new WhatsAppWebOutgoing(Phone, " ", pdf).Identity.ShouldBe("lab-report.pdf");
    }

    private sealed class FakeAcknowledgements : IWhatsAppWebAcknowledgements
    {
        public WhatsAppWebAcknowledgement? Current { get; set; } = new()
        {
            StatementVersion = WhatsAppWebRisk.StatementVersion,
            AcknowledgedByName = "Asha Rao",
            AcknowledgedAt = Now,
        };

        public Task<WhatsAppWebAcknowledgement?> CurrentAsync(CancellationToken cancellationToken) => Task.FromResult(Current);
    }

    private sealed class FakeSession(FakeLedger ledger) : IWhatsAppWebSession
    {
        public bool RunningHere { get; set; } = true;

        public bool IsRunningHere => RunningHere;

        public WhatsAppWebState State { get; set; } = WhatsAppWebState.Linked;

        public string? Detail { get; set; }

        public WhatsAppWebSendOutcome? Next { get; set; }

        public bool Hang { get; set; }

        public IReadOnlyList<WhatsAppWebBubble>? Chat { get; set; } = [];

        public List<WhatsAppWebOutgoing> Sent { get; } = [];

        public List<string> Looked { get; } = [];

        public async Task<WhatsAppWebSendOutcome> SendAsync(WhatsAppWebOutgoing message, WhatsAppWebSettings settings, CancellationToken cancellationToken)
        {
            Sent.Add(message);
            ledger.StateWhenSent.Add(ledger.Rows.Last(r => r.Recipient == message.Phone).State);
            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Next ?? new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Sent, WhatsAppWebTick.Sent);
        }

        public Task<IReadOnlyList<WhatsAppWebBubble>?> RecentOutgoingAsync(string phone, WhatsAppWebSettings settings, CancellationToken cancellationToken)
        {
            Looked.Add(phone);
            return Task.FromResult(Chat);
        }
    }

    /// <summary>The ledger in memory, with the fingerprints computed as the real one does, by a stand-in keyed hash.</summary>
    private sealed class FakeLedger : IWhatsAppWebLedger
    {
        public List<WhatsAppWebSend> Rows { get; } = [];

        /// <summary>The state of the row each time the browser was asked to send.</summary>
        public List<WhatsAppWebSendState> StateWhenSent { get; } = [];

        public int SentToday { get; set; }

        public int SentToRecipientToday { get; set; }

        public DateTimeOffset? NextSendAfter { get; set; }

        public string Fingerprint(string normalized) => "fp:" + normalized;

        public WhatsAppWebSend Seed(string reference, WhatsAppWebOutgoing message, WhatsAppWebSendState state)
        {
            var row = Row(reference, message, Now - TimeSpan.FromMinutes(10));
            row.State = state;
            Rows.Add(row);
            return row;
        }

        public Task<WhatsAppWebEntry?> FindAsync(string reference, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.Reference == reference) is { } row ? Entry(row) : null);

        public Task<WhatsAppWebUsage> UsageAsync(string phone, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(new WhatsAppWebUsage(SentToday, SentToRecipientToday, NextSendAfter));

        public Task<WhatsAppWebEntry> AddAsync(string reference, WhatsAppWebOutgoing message, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var row = Row(reference, message, now);
            Rows.Add(row);
            return Task.FromResult(Entry(row));
        }

        public Task MarkSendingAsync(Guid id, DateTimeOffset now, TimeSpan holdNext, CancellationToken cancellationToken)
        {
            var row = Rows.Single(r => r.Id == id);
            (row.State, row.SendingAt, row.NextSendAfter) = (WhatsAppWebSendState.Sending, now, now + holdNext);
            row.Attempts++;
            return Task.CompletedTask;
        }

        public Task MarkSentAsync(Guid id, DateTimeOffset sentAt, DateTimeOffset nextSendAfter, WhatsAppWebTick tick, CancellationToken cancellationToken)
        {
            var row = Rows.Single(r => r.Id == id);
            (row.State, row.SentAt, row.NextSendAfter, row.Error) = (WhatsAppWebSendState.Sent, sentAt, nextSendAfter, null);
            WhatsAppWebLedger.Ticks(row, tick, sentAt);
            return Task.CompletedTask;
        }

        public Task MarkNotSentAsync(Guid id, string error, CancellationToken cancellationToken)
        {
            var row = Rows.Single(r => r.Id == id);
            (row.State, row.Error) = (WhatsAppWebSendState.Pending, error);
            return Task.CompletedTask;
        }

        public Task MarkUncertainAsync(Guid id, string error, CancellationToken cancellationToken)
        {
            Rows.Single(r => r.Id == id).Error = error;
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken)
        {
            var row = Rows.Single(r => r.Id == id);
            (row.State, row.Error) = (WhatsAppWebSendState.Failed, error);
            return Task.CompletedTask;
        }

        private WhatsAppWebSend Row(string reference, WhatsAppWebOutgoing message, DateTimeOffset at) => new()
        {
            Id = Guid.CreateVersion7(),
            Reference = reference,
            Recipient = message.Phone,
            RecipientIndex = "ix:" + message.Phone,
            Fingerprint = Fingerprint(message.Identity),
            PrefixFingerprint = message.Identity.Length > WhatsAppWebText.PrefixLength ? Fingerprint(message.Identity[..WhatsAppWebText.PrefixLength]) : null,
            IsDocument = message.Document is not null,
            CreatedAt = at,
        };

        private static WhatsAppWebEntry Entry(WhatsAppWebSend row) =>
            new(row.Id, row.Reference, row.State, row.Recipient, row.Fingerprint, row.PrefixFingerprint, row.Error);
    }
}
