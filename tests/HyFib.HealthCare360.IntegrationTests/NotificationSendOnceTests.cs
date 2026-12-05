using System.Text.Json;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient message is sent at most once, however often its outbox message is delivered (platform-integrity-4, review of
/// 4 December 2026). Before, the log's outcome was saved with the outbox's commit and with the handler's cancellable token: a
/// run interrupted after the provider accepted the SMS, or whose commit failed, sent it again on the retry.
/// </summary>
public sealed class NotificationSendOnceTests(HospitalServer server)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_whose_earlier_try_stopped_while_sending_is_not_sent_again()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var delivery = await AlertAsync(db, NotificationStatus.Queued, sendingAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        var sms = new FakeSms();

        await Handler(scope, sms).HandleAsync(Message(delivery), Ct);

        sms.Sent.ShouldBeEmpty();
        var log = await LogAsync(delivery.LogId);
        log.Status.ShouldBe(NotificationStatus.Failed);
        log.Error.ShouldBe(NotificationDeliveryHandler.InterruptedWhileSending);
        log.SendingAt.ShouldNotBeNull("left marked, so that no later run sends it");
    }

    [Fact]
    public async Task A_message_sent_whose_outbox_message_runs_again_is_not_sent_twice()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var delivery = await AlertAsync(db, NotificationStatus.Queued);
        var sms = new FakeSms();

        await Handler(scope, sms).HandleAsync(Message(delivery), Ct);
        await Handler(scope, sms).HandleAsync(Message(delivery), Ct);

        sms.Sent.ShouldHaveSingleItem();
        var log = await LogAsync(delivery.LogId);
        log.Status.ShouldBe(NotificationStatus.Sent);
        log.SendingAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_send_whose_time_is_up_as_the_provider_answers_still_records_that_it_went()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var delivery = await AlertAsync(db, NotificationStatus.Queued);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sms = new FakeSms { AfterSend = timeout.Cancel };

        await Handler(scope, sms).HandleAsync(Message(delivery), timeout.Token);

        sms.Sent.ShouldHaveSingleItem();
        (await LogAsync(delivery.LogId)).Status.ShouldBe(NotificationStatus.Sent);
    }

    [Fact]
    public async Task A_message_that_failed_is_tried_again()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var delivery = await AlertAsync(db, NotificationStatus.Queued);

        await Should.ThrowAsync<InvalidOperationException>(() => Handler(scope, new FakeSms { Refuse = true }).HandleAsync(Message(delivery), Ct));
        var failed = await LogAsync(delivery.LogId);
        failed.Status.ShouldBe(NotificationStatus.Failed);
        failed.SendingAt.ShouldBeNull("the provider refused it: it did not go");

        var sms = new FakeSms();
        await Handler(scope, sms).HandleAsync(Message(delivery), Ct);
        sms.Sent.ShouldHaveSingleItem();
        (await LogAsync(delivery.LogId)).Status.ShouldBe(NotificationStatus.Sent);
    }

    private static async Task<NotificationDelivery> AlertAsync(HospitalDbContext db, NotificationStatus status, DateTimeOffset? sendingAt = null)
    {
        var log = new NotificationLog
        {
            CreatedAt = DateTimeOffset.UtcNow,
            Channel = NotificationChannel.Sms,
            TemplateKey = "system.alert",
            Status = status,
            SendingAt = sendingAt,
        };
        db.Add(log);
        await db.SaveChangesAsync(Ct);
        return new NotificationDelivery(log.Id, "system.alert", NotificationChannel.Sms, "+919800000001", "IT on-call", "en",
            new Dictionary<string, string> { ["server"] = "HC360-SRV", ["message"] = "The server's disk is nearly full." }, null);
    }

    private async Task<NotificationLog> LogAsync(Guid logId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationLog>().AsNoTracking().SingleAsync(l => l.Id == logId, Ct);
    }

    private static OutboxMessage Message(NotificationDelivery delivery) =>
        new() { Type = NotificationService.SmsType, Payload = JsonSerializer.Serialize(delivery, Json) };

    // As the outbox resolves it: with the context factory, so the mark and the outcome commit on connections of their own.
    private static SmsDeliveryHandler Handler(AsyncServiceScope scope, ISmsSender sms) => new(
        scope.ServiceProvider.GetRequiredService<HospitalDbContext>(), scope.ServiceProvider.GetRequiredService<NotificationTemplateRenderer>(),
        [], sms, TimeProvider.System, NullLogger<SmsDeliveryHandler>.Instance, null,
        scope.ServiceProvider.GetRequiredService<IDbContextFactory<HospitalDbContext>>());

    private sealed class FakeSms : ISmsSender
    {
        public List<SmsMessage> Sent { get; } = [];

        public bool Refuse { get; init; }

        public Action? AfterSend { get; init; }

        public string Provider => "fake";

        public Task<SendResult> SendAsync(SmsMessage message, CancellationToken cancellationToken)
        {
            if (Refuse)
            {
                return Task.FromResult(SendResult.Fail("The number is not valid."));
            }

            Sent.Add(message);
            AfterSend?.Invoke();
            return Task.FromResult(SendResult.Ok("sms-" + Sent.Count));
        }
    }
}
