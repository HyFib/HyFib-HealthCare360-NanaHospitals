using HyFib.HealthCare360.Integrations.Domain;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>Whether an administrator has acknowledged the WhatsApp Web provider's risks (WAW-02).</summary>
internal interface IWhatsAppWebAcknowledgements
{
    /// <summary>The latest acknowledgement of the current statement, or null when nobody has acknowledged it.</summary>
    Task<WhatsAppWebAcknowledgement?> CurrentAsync(CancellationToken cancellationToken);
}

internal sealed class WhatsAppWebAcknowledgements(HospitalDbContext db) : IWhatsAppWebAcknowledgements
{
    public Task<WhatsAppWebAcknowledgement?> CurrentAsync(CancellationToken cancellationToken) =>
        db.Set<WhatsAppWebAcknowledgement>().AsNoTracking()
            .Where(a => a.StatementVersion == WhatsAppWebRisk.StatementVersion)
            .OrderByDescending(a => a.AcknowledgedAt)
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>
/// Sends one message through WhatsApp Web as close to exactly once as a browser allows (WAW-03 to WAW-05): the ledger
/// says what is known about each reference; the caps and pacing decide when; and a try that finds an earlier one cut
/// short mid-send looks for the message in the chat before sending it again. What it answers tells the outbox what to
/// do: not linked or busy, it is unreachable for now; a number not on WhatsApp is refused for good; a message that must
/// wait its turn, or for tomorrow once the day's cap is reached, waits with all the provider's messages, keeping its
/// place; one whose number has had its day's messages waits alone.
/// </summary>
internal sealed class WhatsAppWebSender(IWhatsAppWebSession session, IWhatsAppWebLedger ledger, IWhatsAppWebAcknowledgements acknowledgements, TimeProvider time)
{
    public const string NotAcknowledged =
        "WhatsApp Web is chosen, but no administrator has acknowledged its risks: Administration, Integrations, WhatsApp Web.";

    public const string NotHere =
        "WhatsApp Web runs on the server that runs the background jobs, not on this one. Its messages are sent from there.";

    public async Task<SendResult> SendAsync(WhatsAppWebOutgoing message, string? reference, WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        if (await acknowledgements.CurrentAsync(cancellationToken) is null)
        {
            return SendResult.Fail(NotAcknowledged);
        }

        if (message.Identity.Length == 0)
        {
            return SendResult.Fail("There is nothing to send.");
        }

        reference = string.IsNullOrWhiteSpace(reference) ? "waweb-" + Guid.CreateVersion7().ToString("N") : reference.Trim();
        var entry = await ledger.FindAsync(reference, cancellationToken);
        switch (entry?.State)
        {
            case WhatsAppWebSendState.Sent:
                // Sent by an earlier try whose outcome was lost: never again.
                return SendResult.Ok(entry.ProviderMessageId);
            case WhatsAppWebSendState.Failed:
                return SendResult.Rejected(entry.Error ?? WhatsAppWebSession.NotOnWhatsApp);
        }

        if (!session.IsRunningHere)
        {
            // On the server that runs the jobs the session says why it does not run (not chosen, logged out, failing);
            // on any other server it never runs.
            return SendResult.Unreachable(session.Detail ?? NotHere);
        }

        if (session.State != WhatsAppWebState.Linked)
        {
            return SendResult.Unreachable(WhatsAppWebSession.NotLinkedText(session.State));
        }

        if (entry is { State: WhatsAppWebSendState.Sending })
        {
            // An earlier try began sending and never ended: the message may already be in the chat.
            var bubbles = await session.RecentOutgoingAsync(entry.Phone, settings, cancellationToken);
            if (bubbles is null)
            {
                return SendResult.Unreachable("WhatsApp Web could not open the chat to check whether an earlier try sent this message.");
            }

            if (Find(bubbles, entry) is { } found)
            {
                var at = time.GetUtcNow();
                await ledger.MarkSentAsync(entry.Id, at, WhatsAppWebPacer.NextAfter(at, settings), found.Tick, CancellationToken.None);
                return SendResult.Ok(entry.ProviderMessageId);
            }
        }

        var now = time.GetUtcNow();
        var pace = WhatsAppWebPacer.Check(now, await ledger.UsageAsync(message.Phone, now, cancellationToken), settings);
        switch (pace.Gate)
        {
            // The pace and the day's cap are the provider's: the outbox holds all of its messages until then, and this one
            // keeps its place. One number's cap holds only the messages to that number.
            case WhatsAppWebGate.DailyCapReached:
                return SendResult.Later(pace.Reason!, pace.Wait, pausesProvider: true);
            case WhatsAppWebGate.RecipientCapReached:
                return SendResult.Later(pace.Reason!, pace.Wait);
            case WhatsAppWebGate.Wait when pace.Wait > WhatsAppWebPacer.WaitInPlace:
                return SendResult.Later(pace.Reason!, pace.Wait, pausesProvider: true);
            case WhatsAppWebGate.Wait:
                await Task.Delay(pace.Wait, time, cancellationToken);
                break;
        }

        entry ??= await ledger.AddAsync(reference, message, time.GetUtcNow(), cancellationToken);
        await ledger.MarkSendingAsync(entry.Id, time.GetUtcNow(), settings.MinimumInterval, cancellationToken);
        WhatsAppWebSendOutcome outcome;
        try
        {
            outcome = await session.SendAsync(message, settings, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cut short (the outbox's time ran out, or the server is stopping): it stays Sending, for the next try to check.
            await ledger.MarkUncertainAsync(entry.Id, "The send was cut short; the next try checks the chat first.", CancellationToken.None);
            throw;
        }

        // The outcome is recorded whatever happens to this delivery now.
        switch (outcome.Status)
        {
            case WhatsAppWebSendStatus.Sent:
                var sentAt = time.GetUtcNow();
                await ledger.MarkSentAsync(entry.Id, sentAt, WhatsAppWebPacer.NextAfter(sentAt, settings), outcome.Tick, CancellationToken.None);
                return SendResult.Ok(entry.ProviderMessageId);
            case WhatsAppWebSendStatus.NotOnWhatsApp:
                await ledger.MarkFailedAsync(entry.Id, WhatsAppWebSession.NotOnWhatsApp, CancellationToken.None);
                return SendResult.Rejected(WhatsAppWebSession.NotOnWhatsApp);
            case WhatsAppWebSendStatus.Uncertain:
                var uncertain = outcome.Detail ?? "WhatsApp Web did not confirm the message.";
                await ledger.MarkUncertainAsync(entry.Id, uncertain, CancellationToken.None);
                return SendResult.Unreachable(uncertain);
            default:
                var notSent = outcome.Detail ?? "WhatsApp Web did not send the message.";
                await ledger.MarkNotSentAsync(entry.Id, notSent, CancellationToken.None);
                return SendResult.Unreachable(notSent);
        }
    }

    private WhatsAppWebBubble? Find(IReadOnlyList<WhatsAppWebBubble> bubbles, WhatsAppWebEntry entry) =>
        WhatsAppWebText.Find(bubbles, entry.Fingerprint, entry.PrefixFingerprint, ledger.Fingerprint);
}
