using System.Globalization;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Features.Webhooks;
using HyFib.HealthCare360.Integrations.Sms;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>The STOP and START keywords the WhatsApp opt-out policy knows (<see cref="WhatsAppWebhookParser.Classify"/>).</summary>
internal static class WhatsAppWebKeywords
{
    public static readonly IReadOnlyList<string> All = ["STOP", "STOP ALL", "UNSUBSCRIBE", "OPT OUT", "OPTOUT", "START", "SUBSCRIBE", "OPT IN", "OPTIN", "UNSTOP"];
}

/// <summary>
/// Runs the WhatsApp Web session (WAW-02) on the server that runs the background jobs: a job, so with several servers
/// only the holder of the job lease runs a browser. It starts the browser when WhatsApp Web is the chosen provider and an
/// administrator has acknowledged its risks, watches the page, starts the browser again after a pause when it fails,
/// carries out administrators' requests (relink, log out, test), publishes the state for the other servers and the
/// administration page, and, while idle and linked, passes on ticks (WAW-06) and looks at unread chats for STOP and
/// START (WAW-07).
/// </summary>
internal sealed class WhatsAppWebHost(
    IServiceScopeFactory scopes, WhatsAppWebSession session, WhatsAppWebStatusBoard board, IOptions<PlatformOptions> platform,
    TimeProvider time, ILogger<WhatsAppWebHost> logger) : BackgroundService
{
    public const string LoggedOutDetail = "An administrator logged WhatsApp Web out. Press Relink to link it again.";

    public const string NotChosenDetail =
        "WhatsApp Web is not the provider of the WhatsApp settings for all facilities (or WhatsApp is off there), so its session does not run.";

    /// <summary>How long after a start a QR code that timed out is brought back; after that, Relink brings a new one.</summary>
    private static readonly TimeSpan QrWindow = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan ScanEvery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TicksEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PublishEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long the send ledger keeps a message.</summary>
    private static readonly TimeSpan KeepSends = TimeSpan.FromDays(30);

    private readonly WhatsAppWebRestarts _restarts = new();
    private readonly string _node = IntegrationTrace.Truncate(Environment.MachineName, 64)!;
    private DateTimeOffset _nextScan;
    private DateTimeOffset _nextTicks;
    private DateTimeOffset _nextPurge;
    private DateTimeOffset _publishedAt;
    private WhatsAppWebSnapshot? _published;
    private string _selectorVersion = WhatsAppWebSelectors.ShippedVersion;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!platform.Value.RunsJobs)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan pause;
            try
            {
                pause = await CycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The WhatsApp Web session could not be checked; trying again");
                pause = TimeSpan.FromSeconds(30);
            }

            try
            {
                await Task.Delay(pause, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!platform.Value.RunsJobs)
        {
            return;
        }

        await session.StopAsync("The server that runs WhatsApp Web stopped.");
        try
        {
            using var publishing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await PublishAsync(null, force: true, publishing.Token);
        }
        catch (Exception ex)
        {
            // The published state runs out by itself within minutes.
            logger.LogDebug(ex, "The WhatsApp Web state was not published as the server stopped");
        }
    }

    /// <summary>One look at what is wanted and what the session does; the pause before the next.</summary>
    internal async Task<TimeSpan> CycleAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var config = await services.GetRequiredService<IntegrationSettingsReader>()
            .ReadForAllFacilitiesAsync<WhatsAppSettings, WhatsAppSecrets>(IntegrationNames.WhatsApp, requireEnabled: true, cancellationToken);
        var web = config.Settings?.Web ?? new WhatsAppWebSettings();
        _selectorVersion = IntegrationTrace.Truncate(web.Selectors?.Version, 32) ?? WhatsAppWebSelectors.ShippedVersion;
        var commands = services.GetRequiredService<WhatsAppWebCommands>();
        var chosen = config.ActiveProvider == ProviderKeys.WhatsAppWeb;
        var acknowledged = await services.GetRequiredService<IWhatsAppWebAcknowledgements>().CurrentAsync(cancellationToken) is not null;

        foreach (var command in await commands.PendingAsync(cancellationToken))
        {
            await CarryOutAsync(services, commands, command, web, chosen && acknowledged, cancellationToken);
        }

        var loggedOut = await commands.LoggedOutAsync(cancellationToken);
        if (!chosen || !acknowledged || loggedOut)
        {
            var heldLoggedOut = chosen && acknowledged;
            var detail = !chosen ? NotChosenDetail
                : !acknowledged ? WhatsAppWebSender.NotAcknowledged
                : LoggedOutDetail;
            var held = heldLoggedOut ? WhatsAppWebState.LoggedOut : WhatsAppWebState.Stopped;
            if (session.IsRunningHere || session.State != held || session.Detail != detail)
            {
                await session.StopAsync(detail, heldLoggedOut);
            }

            await PublishAsync(services, force: false, cancellationToken);
            return TimeSpan.FromSeconds(15);
        }

        var now = time.GetUtcNow();
        if (!session.IsRunningHere)
        {
            if (!_restarts.MayStart(now))
            {
                return TimeSpan.FromSeconds(2);
            }

            try
            {
                await session.StartAsync(web, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The message names no path; the browser's own output is never logged.
                var wait = _restarts.Failed(now);
                logger.LogWarning("WhatsApp Web did not start ({Reason}); trying again in {Pause}", ex.Message, wait);
                await PublishAsync(services, force: false, cancellationToken);
                return TimeSpan.FromSeconds(2);
            }
        }

        await session.ObserveAsync(web, cancellationToken);
        switch (session.State)
        {
            case WhatsAppWebState.Failed:
                var pause = _restarts.Failed(now);
                logger.LogWarning("The WhatsApp Web browser failed ({Reason}); starting it again in {Pause}", session.Detail, pause);
                break;
            case WhatsAppWebState.Linked or WhatsAppWebState.NeedsQr or WhatsAppWebState.LoggedOut:
                _restarts.Succeeded();
                break;
        }

        if (session.QrExpired && session.StartedAt is { } started && now - started < QrWindow)
        {
            await session.ReloadQrAsync(web, cancellationToken);
        }

        if (session.State == WhatsAppWebState.Linked)
        {
            await IdleWorkAsync(services, web, now, cancellationToken);
        }

        await PublishAsync(services, force: false, cancellationToken);
        return session.State is WhatsAppWebState.Linked or WhatsAppWebState.Disconnected ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(3);
    }

    private async Task CarryOutAsync(
        IServiceProvider services, WhatsAppWebCommands commands, WhatsAppWebCommand command, WhatsAppWebSettings web, bool wanted, CancellationToken cancellationToken)
    {
        switch (command.Kind)
        {
            case WhatsAppWebCommandKind.LogOut:
                await session.LogOutAsync(web, LoggedOutDetail, cancellationToken);
                await commands.CompleteAsync(command, true, "Logged out: the device is unlinked and its keys deleted.", cancellationToken);
                logger.LogInformation("WhatsApp Web logged out at an administrator's request");
                break;
            case WhatsAppWebCommandKind.Relink:
                await session.LogOutAsync(web, "Relinking: a new QR code is on its way.", cancellationToken);
                _restarts.Succeeded();
                await commands.CompleteAsync(command, true, "Relinking: scan the new QR code.", cancellationToken);
                logger.LogInformation("WhatsApp Web relinking at an administrator's request");
                break;
            case WhatsAppWebCommandKind.Test when !wanted:
                await commands.CompleteAsync(command, false, "WhatsApp Web is not the chosen provider, or its risks are not acknowledged.", cancellationToken);
                break;
            case WhatsAppWebCommandKind.Test:
                await TestAsync(services, commands, command, web, cancellationToken);
                break;
        }
    }

    private static async Task TestAsync(
        IServiceProvider services, WhatsAppWebCommands commands, WhatsAppWebCommand command, WhatsAppWebSettings web, CancellationToken cancellationToken)
    {
        if (commands.TestPhoneOf(command) is not { } phone)
        {
            await commands.CompleteAsync(command, false, "The test's number could not be read.", cancellationToken);
            return;
        }

        var trace = services.GetRequiredService<IntegrationTrace>();
        var started = trace.Start();
        var reference = "test-" + command.Id.ToString("N");
        var result = await services.GetRequiredService<WhatsAppWebSender>()
            .SendAsync(new WhatsAppWebOutgoing(phone, WhatsAppWebProvider.TestText), reference, web, cancellationToken);
        if (result is { Success: false, RetryAfter: { } wait, ProviderUnreachable: false } && wait < TimeSpan.FromMinutes(2))
        {
            // Its turn comes in a moment: the next look sends it.
            return;
        }

        await trace.LogAsync(IntegrationNames.WhatsApp, ProviderKeys.WhatsAppWeb, "self_test", result.Success, started, reference,
            $"{{\"to\":\"{Phone.Mask(phone)}\"}}", result.ProviderMessageId, result.Error);
        await commands.CompleteAsync(command, result.Success, result.Success ? "The test message was sent." : result.Error ?? "The test message was not sent.", cancellationToken);
    }

    /// <summary>While linked and idle: ticks passed on, a light look at recent sends' ticks, unread chats checked for STOP and START.</summary>
    private async Task IdleWorkAsync(IServiceProvider services, WhatsAppWebSettings web, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<HospitalDbContext>();
        await ReportDeliveriesAsync(services, db, now, cancellationToken);

        if (now >= _nextTicks)
        {
            _nextTicks = now + TicksEvery;
            await CheckTicksAsync(services, db, web, now, cancellationToken);
        }

        if (web.ScanForOptOuts && now >= _nextScan)
        {
            _nextScan = now + ScanEvery;
            await ScanKeywordsAsync(services, web, now, cancellationToken);
        }

        if (now >= _nextPurge)
        {
            _nextPurge = now + TimeSpan.FromHours(6);
            var before = now - KeepSends;
            await db.Set<WhatsAppWebSend>().Where(x => x.CreatedAt < before).ExecuteDeleteAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Passes two ticks on to the notification log, as a delivery receipt. A send's own ticks wait for this: the
    /// notification log learns the message's id only once the send has returned.
    /// </summary>
    private static async Task ReportDeliveriesAsync(IServiceProvider services, HospitalDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - TimeSpan.FromDays(7);
        var delivered = await db.Set<WhatsAppWebSend>()
            .Where(x => x.DeliveredAt != null && !x.DeliveryReported && x.SentAt > since)
            .OrderBy(x => x.DeliveredAt)
            .Take(50)
            .ToListAsync(cancellationToken);
        if (delivered.Count == 0)
        {
            return;
        }

        await services.GetRequiredService<NotificationLogUpdater>().ApplyAsync(
            delivered.Select(x => new DeliveryReceipt(WhatsAppWebLedger.ProviderMessageIdOf(x.Id), DeliveryOutcome.Delivered, null)), cancellationToken);
        foreach (var row in delivered)
        {
            row.DeliveryReported = true;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>A few recent sends whose ticks may have moved on, each looked at no more than every half hour, for a day.</summary>
    private async Task CheckTicksAsync(IServiceProvider services, HospitalDbContext db, WhatsAppWebSettings web, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - TimeSpan.FromDays(1);
        var checkedBefore = now - TimeSpan.FromMinutes(30);
        var due = await db.Set<WhatsAppWebSend>()
            .Where(x => x.State == WhatsAppWebSendState.Sent && x.ReadAt == null && x.SentAt > since && (x.CheckedAt == null || x.CheckedAt < checkedBefore))
            .OrderBy(x => x.CheckedAt ?? x.SentAt)
            .Take(3)
            .ToListAsync(cancellationToken);
        var protector = services.GetRequiredService<IFieldProtector>();
        foreach (var row in due)
        {
            if (protector.Unprotect(row.Recipient) is not { } phone)
            {
                row.CheckedAt = now;
                continue;
            }

            if (await session.RecentOutgoingAsync(phone, web, cancellationToken) is not { } bubbles)
            {
                break;
            }

            var bubble = WhatsAppWebText.Find(bubbles, row.Fingerprint, row.PrefixFingerprint, text => WhatsAppWebLedger.FingerprintOf(protector, text));
            WhatsAppWebLedger.Ticks(row, bubble?.Tick ?? WhatsAppWebTick.None, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// STOP and START from unread chats, recorded as the Cloud API's webhook records them, so the opt-out policy and its
    /// confirmation work as they do there. Only the keyword is kept; a STOP whose sender's number could not be read is
    /// counted in the log, never named.
    /// </summary>
    private async Task ScanKeywordsAsync(IServiceProvider services, WhatsAppWebSettings web, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var found = await session.ScanKeywordsAsync(web, WhatsAppWebKeywords.All, cancellationToken);
        if (found.Count == 0)
        {
            return;
        }

        var (messages, unreadable) = InboundOf(found, services.GetRequiredService<IFieldProtector>(), now);
        if (unreadable > 0)
        {
            logger.LogWarning("{Count} STOP or START messages on WhatsApp Web came from a chat whose number could not be read; handle them on the phone", unreadable);
        }

        if (messages.Count > 0)
        {
            var saved = await services.GetRequiredService<WhatsAppInboundStore>().SaveAsync(messages, null, cancellationToken);
            logger.LogInformation("WhatsApp Web found {Count} STOP or START messages ({Saved} new)", messages.Count, saved);
        }
    }

    /// <summary>
    /// The keywords found as the inbound messages the Cloud API's webhook would have stored, with the keyword as their only
    /// text, and how many could not be (no number). Each gets an id of its own, a keyed hash of the number, the keyword and
    /// WhatsApp Web's id of the message (else the hospital's day), so the same message found twice is stored once while a
    /// second STOP, after a START, still counts.
    /// </summary>
    internal static (IReadOnlyList<WhatsAppInbound> Messages, int Unreadable) InboundOf(
        IReadOnlyList<WhatsAppWebKeywordMessage> found, IFieldProtector protector, DateTimeOffset now)
    {
        var day = WhatsAppWebDay.StartOf(now).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var messages = found
            .Where(f => f.Phone is not null && WhatsAppWebhookParser.Classify(f.Keyword) != WhatsAppKeyword.None)
            .Select(f => new WhatsAppInbound(
                "waweb-in-" + protector.FixedBlindIndex($"{f.Phone}|{f.Keyword}|{f.MessageId ?? day}")[..40], f.Phone!.TrimStart('+'), null, "text", f.Keyword,
                null, null, now, null))
            .ToList();
        return (messages, found.Count - messages.Count);
    }

    /// <summary>Publishes the state when it changed, and every half minute so the other servers know this one still runs it.</summary>
    private async Task PublishAsync(IServiceProvider? services, bool force, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var (sentToday, lastSentAt) = services is null ? (_published?.SentToday ?? 0, _published?.LastSentAt) : await SentTodayAsync(services, now, cancellationToken);
        var snapshot = new WhatsAppWebSnapshot(
            session.State, session.StateSince, session.Detail, session.QrExpired ? null : session.Qr, sentToday, lastSentAt, _selectorVersion);
        if (!force && snapshot == _published && now - _publishedAt < PublishEvery)
        {
            return;
        }

        await board.PublishAsync(_node, snapshot, cancellationToken);
        (_published, _publishedAt) = (snapshot, now);
    }

    private static async Task<(int Count, DateTimeOffset? Last)> SentTodayAsync(IServiceProvider services, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var dayStart = WhatsAppWebDay.StartOf(now);
        var sends = services.GetRequiredService<HospitalDbContext>().Set<WhatsAppWebSend>().AsNoTracking();
        var count = await sends.CountAsync(x => x.SentAt >= dayStart, cancellationToken);
        var last = await sends.Where(x => x.SentAt != null).MaxAsync(x => x.SentAt, cancellationToken);
        return (count, last);
    }
}
