using System.Text.Json;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An in-app alert made by an outbox handler appears once, however often its message is delivered (platform-integrity-4,
/// review of 4 December 2026). The alert commits at once, on a context of its own, not with the message: before, a run whose
/// commit failed, or that timed out after the alert, alerted everyone again on the retry.
/// </summary>
public sealed class InAppAlertOnceTests(HospitalServer server)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_delivered_again_alerts_no_one_twice_and_another_message_alerts_again()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var title = "Critical potassium " + Guid.NewGuid().ToString("N")[..8];
        var message = Alert([first], title);

        await DeliverAsync(message);
        // Delivered again, now to one more: the earlier run's alert is not made twice, the one it did not make is made.
        await DeliverAsync(Alert([first, second], title, message.Id));

        (await AlertsAsync(first, title)).ShouldBe(1);
        (await AlertsAsync(second, title)).ShouldBe(1);

        // Another message with the same words is another alert.
        await DeliverAsync(Alert([first], title));
        (await AlertsAsync(first, title)).ShouldBe(2);
    }

    [Fact]
    public async Task An_alert_made_outside_the_outbox_is_made_each_time()
    {
        var user = Guid.NewGuid();
        var title = "Shift handover " + Guid.NewGuid().ToString("N")[..8];
        await using var scope = server.Services.CreateAsyncScope();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();

        await notifications.NotifyUsersAsync([user], title, null, null, "general", cancellationToken: Ct);
        await notifications.NotifyUsersAsync([user], title, null, null, "general", cancellationToken: Ct);

        (await AlertsAsync(user, title)).ShouldBe(2);
    }

    /// <summary>One run of the message's handler, as the outbox makes it.</summary>
    private async Task DeliverAsync(OutboxMessage message)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IOutboxHandler>().Single(h => h.Type == message.Type);
        using var delivery = OutboxDeliveryContext.Begin(message.Id);
        await handler.HandleAsync(message, Ct);
    }

    private async Task<int> AlertsAsync(Guid userId, string title)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .CountAsync(n => n.UserId == userId && n.Title == title, Ct);
    }

    // The diagnostics module's alert to named staff (DiagnosticsUserAlertOutboxHandler), its payload as the module writes it.
    private static OutboxMessage Alert(IReadOnlyList<Guid> userIds, string title, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        Type = "diagnostics.user-alert",
        Payload = JsonSerializer.Serialize(
            new { UserIds = userIds, FacilityId = Guid.NewGuid(), Title = title, Body = "K+ 6.9 mmol/L", Link = "/lab", Severity = "critical" }, Json),
    };
}
