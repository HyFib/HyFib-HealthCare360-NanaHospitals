using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-02, WAW-04, WAW-05: the WhatsApp Web provider's rules, apart from the browser: the pacing and the caps, which
/// count in the hospital's day; the session's states as its page changes; the pauses before a browser that failed starts
/// again; and how a message is found again among the chat's bubbles.
/// </summary>
public sealed class WhatsAppWebRulesTests
{
    // 10:00 in India.
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 4, 30, 0, TimeSpan.Zero);

    private static readonly WhatsAppWebSettings Defaults = new();

    [Fact]
    public void The_defaults_are_slow_and_small()
    {
        (Defaults.MinimumInterval, Defaults.Jitter, Defaults.Cap, Defaults.RecipientCap).ShouldBe(
            (TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), 200, 5));
        Defaults.ScanForOptOuts.ShouldBeTrue();
        Defaults.Selectors.Version.ShouldBe(WhatsAppWebSelectors.ShippedVersion);
    }

    [Fact]
    public void A_typing_slip_cannot_turn_the_safety_off()
    {
        var careless = new WhatsAppWebSettings
        {
            MinimumSecondsBetweenSends = 0,
            JitterSeconds = -5,
            DailyCap = 100_000,
            PerRecipientDailyCap = 0,
            AlertAfterMinutes = 0,
            Timings = new WhatsAppWebTimings { ChatOpenSeconds = 600, SendConfirmSeconds = 0 },
        };

        (careless.MinimumInterval, careless.Jitter, careless.Cap, careless.RecipientCap, careless.AlertAfter).ShouldBe(
            (TimeSpan.FromSeconds(10), TimeSpan.Zero, 1000, 1, TimeSpan.FromMinutes(5)));

        // A send's waits stay inside the 30 seconds an outbox delivery has.
        (careless.Timings.ChatOpen, careless.Timings.SendConfirm).ShouldBe((TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void The_hospital_s_day_starts_at_midnight_in_india()
    {
        // 23:59 on the 5th in India, then 00:01 on the 6th.
        WhatsAppWebDay.StartOf(new DateTimeOffset(2026, 12, 5, 18, 29, 0, TimeSpan.Zero)).ShouldBe(new DateTimeOffset(2026, 12, 4, 18, 30, 0, TimeSpan.Zero));
        WhatsAppWebDay.StartOf(new DateTimeOffset(2026, 12, 5, 18, 31, 0, TimeSpan.Zero)).ShouldBe(new DateTimeOffset(2026, 12, 5, 18, 30, 0, TimeSpan.Zero));
        WhatsAppWebDay.NextStartAfter(Now).ShouldBe(new DateTimeOffset(2026, 12, 5, 18, 30, 0, TimeSpan.Zero));
        WhatsAppWebDay.StartOf(Now).Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void A_message_goes_when_its_turn_has_come_and_no_cap_is_reached()
    {
        WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(199, 4, Now - TimeSpan.FromSeconds(1)), Defaults).Gate.ShouldBe(WhatsAppWebGate.Go);
        WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(0, 0, null), Defaults).ShouldBe(new WhatsAppWebPace(WhatsAppWebGate.Go, TimeSpan.Zero, null));
    }

    [Fact]
    public void A_message_too_soon_after_the_last_waits_for_the_rest_of_the_gap()
    {
        var pace = WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(10, 0, Now + TimeSpan.FromSeconds(42)), Defaults);

        (pace.Gate, pace.Wait).ShouldBe((WhatsAppWebGate.Wait, TimeSpan.FromSeconds(42)));
        pace.Reason.ShouldNotBeNull().ShouldContain("waits its turn");
    }

    [Fact]
    public void The_day_s_cap_holds_every_message_until_the_next_day_in_india_and_spreads_the_morning()
    {
        var capped = new WhatsAppWebSettings { DailyCap = 50 };

        var early = WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(50, 0, null), capped, _ => 0);
        var late = WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(50, 0, null), capped, max => max - 1);

        early.Gate.ShouldBe(WhatsAppWebGate.DailyCapReached);
        early.Reason.ShouldBe("WhatsApp Web has sent its 50 messages for today; the rest go tomorrow.");
        (Now + early.Wait).ShouldBe(new DateTimeOffset(2026, 12, 5, 18, 30, 0, TimeSpan.Zero));
        (late.Wait - early.Wait).ShouldBe(TimeSpan.FromSeconds((15 * 60) - 1));
    }

    [Fact]
    public void One_number_gets_no_more_than_its_cap_a_day_while_others_still_get_theirs()
    {
        var pace = WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(20, 5, null), Defaults, _ => 0);

        pace.Gate.ShouldBe(WhatsAppWebGate.RecipientCapReached);
        (Now + pace.Wait).ShouldBe(WhatsAppWebDay.NextStartAfter(Now));
        WhatsAppWebPacer.Check(Now, new WhatsAppWebUsage(20, 4, null), Defaults).Gate.ShouldBe(WhatsAppWebGate.Go);
    }

    [Fact]
    public void The_gap_after_a_message_is_the_minimum_and_a_random_part_of_the_jitter()
    {
        WhatsAppWebPacer.NextAfter(Now, Defaults, _ => 0).ShouldBe(Now + TimeSpan.FromSeconds(30));
        WhatsAppWebPacer.NextAfter(Now, Defaults, max => max - 1).ShouldBe(Now + TimeSpan.FromSeconds(60));
        WhatsAppWebPacer.NextAfter(Now, new WhatsAppWebSettings { JitterSeconds = 0 }, _ => throw new InvalidOperationException("No jitter, no draw.")).ShouldBe(
            Now + TimeSpan.FromSeconds(30));

        var gaps = Enumerable.Range(0, 200).Select(_ => WhatsAppWebPacer.NextAfter(Now, Defaults) - Now).ToList();
        gaps.ShouldAllBe(gap => gap >= TimeSpan.FromSeconds(30) && gap <= TimeSpan.FromSeconds(60));
        gaps.Distinct().Count().ShouldBeGreaterThan(1, "the gaps do not go like clockwork");
    }

    [Fact]
    public void The_session_follows_its_page_from_the_qr_code_to_linked_and_back()
    {
        var clock = new TestClock(Now);
        var machine = new WhatsAppWebStateMachine(clock);
        machine.State.ShouldBe(WhatsAppWebState.Stopped);

        machine.Starting();
        machine.Observe(WhatsAppWebScreen.Loading, TimeSpan.FromSeconds(90));
        machine.State.ShouldBe(WhatsAppWebState.Starting);

        clock.Advance(TimeSpan.FromSeconds(5));
        machine.Observe(WhatsAppWebScreen.Qr, TimeSpan.FromSeconds(90));
        (machine.State, machine.Since).ShouldBe((WhatsAppWebState.NeedsQr, clock.Now));
        machine.Detail.ShouldNotBeNull().ShouldContain("Linked devices");

        clock.Advance(TimeSpan.FromMinutes(1));
        machine.Observe(WhatsAppWebScreen.Chats, TimeSpan.FromSeconds(90));
        (machine.State, machine.Since, machine.Detail).ShouldBe((WhatsAppWebState.Linked, clock.Now, null));

        clock.Advance(TimeSpan.FromMinutes(1));
        machine.Observe(WhatsAppWebScreen.Offline, TimeSpan.FromSeconds(90));
        machine.State.ShouldBe(WhatsAppWebState.Disconnected);
        machine.Observe(WhatsAppWebScreen.Chats, TimeSpan.FromSeconds(90));
        machine.State.ShouldBe(WhatsAppWebState.Linked);

        // The phone unlinked the device: a QR code after being linked means logged out, not a first link.
        var since = clock.Now + TimeSpan.FromMinutes(1);
        clock.Now = since;
        machine.Observe(WhatsAppWebScreen.Qr, TimeSpan.FromSeconds(90));
        machine.State.ShouldBe(WhatsAppWebState.LoggedOut);
        clock.Advance(TimeSpan.FromMinutes(1));
        machine.Observe(WhatsAppWebScreen.Qr, TimeSpan.FromSeconds(90));
        (machine.State, machine.Since).ShouldBe((WhatsAppWebState.LoggedOut, since), "the same state keeps its start");
    }

    [Fact]
    public void A_page_that_never_loads_fails_the_start_and_failing_again_and_again_is_one_spell()
    {
        var clock = new TestClock(Now);
        var machine = new WhatsAppWebStateMachine(clock);

        machine.Starting();
        clock.Advance(TimeSpan.FromSeconds(91));
        machine.Observe(WhatsAppWebScreen.Loading, TimeSpan.FromSeconds(90));
        machine.State.ShouldBe(WhatsAppWebState.Failed);
        var down = machine.Since;

        // Started again, it gets its own full time to load, but the spell it is down for goes on.
        clock.Advance(TimeSpan.FromSeconds(30));
        machine.Starting();
        clock.Advance(TimeSpan.FromSeconds(60));
        machine.Observe(WhatsAppWebScreen.Loading, TimeSpan.FromSeconds(90));
        (machine.State, machine.Since).ShouldBe((WhatsAppWebState.Starting, down));
        machine.Failed("The WhatsApp Web browser stopped.");
        (machine.State, machine.Since, machine.Detail).ShouldBe((WhatsAppWebState.Failed, down, "The WhatsApp Web browser stopped."));

        clock.Advance(TimeSpan.FromSeconds(10));
        machine.Starting();
        machine.Observe(WhatsAppWebScreen.Chats, TimeSpan.FromSeconds(90));
        (machine.State, machine.Since).ShouldBe((WhatsAppWebState.Linked, clock.Now));
    }

    [Fact]
    public void Logged_out_on_purpose_the_next_qr_code_is_a_new_link()
    {
        var machine = new WhatsAppWebStateMachine(new TestClock(Now));
        machine.Observe(WhatsAppWebScreen.Chats, TimeSpan.FromSeconds(90));

        machine.LoggedOut("Relinking: a new QR code is on its way.");
        machine.State.ShouldBe(WhatsAppWebState.LoggedOut);
        machine.Stopped(null);
        machine.Starting();
        machine.Observe(WhatsAppWebScreen.Qr, TimeSpan.FromSeconds(90));

        machine.State.ShouldBe(WhatsAppWebState.NeedsQr);
    }

    [Fact]
    public void A_browser_that_keeps_failing_waits_longer_each_time_up_to_five_minutes_and_a_good_start_resets_that()
    {
        var restarts = new WhatsAppWebRestarts();

        restarts.MayStart(Now).ShouldBeTrue();
        Enumerable.Range(0, 8).Select(_ => restarts.Failed(Now).TotalSeconds).ShouldBe([5, 15, 30, 60, 120, 300, 300, 300]);
        restarts.MayStart(Now + TimeSpan.FromSeconds(299)).ShouldBeFalse();
        restarts.MayStart(Now + TimeSpan.FromSeconds(300)).ShouldBeTrue();

        restarts.Succeeded();
        restarts.Failures.ShouldBe(0);
        restarts.MayStart(Now).ShouldBeTrue();
        restarts.Failed(Now).ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_message_matches_its_bubble_whatever_spaces_and_formatting_marks_whatsapp_shows()
    {
        WhatsAppWebText.Normalize("  Your *bill*   is\nready.‎ ").ShouldBe("Your bill is ready.");
        WhatsAppWebText.Normalize(null).ShouldBeEmpty();
        WhatsAppWebText.Normalize(" \n ").ShouldBeEmpty();

        var bubble = new WhatsAppWebBubble("Your bill is ready.", "Your bill is ready.\n10:02", WhatsAppWebTick.Sent);
        WhatsAppWebText.Shows(bubble, WhatsAppWebText.Normalize("Your *bill* is ready.")).ShouldBeTrue();
        WhatsAppWebText.Shows(bubble, "Your bill is ready").ShouldBeFalse();
        WhatsAppWebText.Shows(bubble, string.Empty).ShouldBeFalse();
    }

    [Fact]
    public void A_long_message_shown_cut_short_matches_by_its_start_and_a_document_by_its_file_name()
    {
        var text = string.Join(' ', Enumerable.Range(1, 120).Select(i => $"word{i}"));
        var start = WhatsAppWebText.Normalize(text)[..WhatsAppWebText.PrefixLength];
        var cut = new WhatsAppWebBubble(start + "… Read more", start + "… Read more\n10:02", WhatsAppWebTick.Delivered);
        WhatsAppWebText.Shows(cut, WhatsAppWebText.Normalize(text)).ShouldBeTrue();

        var document = new WhatsAppWebBubble(string.Empty, "PDF\nlab-report.pdf\n1 page\n10:03", WhatsAppWebTick.Sent);
        WhatsAppWebText.Shows(document, "lab-report.pdf").ShouldBeTrue();
        WhatsAppWebText.Candidates(document.Text, document.Whole).ShouldBe(["PDF", "lab-report.pdf", "1 page", "10:03"]);
    }

    [Fact]
    public void The_newest_bubble_with_the_message_s_keyed_hash_is_found_without_the_text_being_kept()
    {
        static string Hash(string text) => "h:" + text.Length + ":" + text.GetHashCode(StringComparison.Ordinal);
        var bubbles = new[]
        {
            new WhatsAppWebBubble("Your bill is ready.", "Your bill is ready.\n09:00", WhatsAppWebTick.Read),
            new WhatsAppWebBubble("Something else.", "Something else.\n09:30", WhatsAppWebTick.Read),
            new WhatsAppWebBubble("Your bill is ready.", "Your bill is ready.\n10:00", WhatsAppWebTick.Delivered),
        };

        WhatsAppWebText.Find(bubbles, Hash("Your bill is ready."), null, Hash).ShouldBe(bubbles[2]);
        WhatsAppWebText.Find(bubbles, Hash("Not sent."), null, Hash).ShouldBeNull();

        var text = string.Join(' ', Enumerable.Range(1, 120).Select(i => $"word{i}"));
        var start = WhatsAppWebText.Normalize(text)[..WhatsAppWebText.PrefixLength];
        var cut = new WhatsAppWebBubble(start + "… Read more", start + "… Read more", WhatsAppWebTick.Sent);
        WhatsAppWebText.Find([cut], Hash(WhatsAppWebText.Normalize(text)), Hash(start), Hash).ShouldBe(cut);
    }
}
