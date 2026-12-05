using System.Text.Json;
using HyFib.HealthCare360.Integrations.WhatsApp;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A send with no record of its own to mark (a WhatsApp STOP confirmation, a scheduled report e-mail) is made at most once,
/// however often its outbox message is delivered (platform-integrity-4, review of 4 December 2026).
/// </summary>
public sealed class OutboxSendOnceTests(HospitalServer server)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_send_is_begun_once_a_refused_one_is_tried_again_and_one_that_went_is_never_made_again()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var sends = scope.ServiceProvider.GetRequiredService<OutboxSendOnce>();
        var refused = Guid.CreateVersion7();
        var took = Guid.CreateVersion7();
        var stopped = Guid.CreateVersion7();

        (await sends.BeginAsync(refused, Ct)).ShouldBe(OutboxSendStart.Send);
        await sends.EndAsync(refused, sent: false);
        (await sends.BeginAsync(refused, Ct)).ShouldBe(OutboxSendStart.Send, "the provider refused it: it did not go");

        (await sends.BeginAsync(took, Ct)).ShouldBe(OutboxSendStart.Send);
        await sends.EndAsync(took, sent: true);
        (await sends.BeginAsync(took, Ct)).ShouldBe(OutboxSendStart.AlreadySent);

        (await sends.BeginAsync(stopped, Ct)).ShouldBe(OutboxSendStart.Send);
        (await sends.BeginAsync(stopped, Ct)).ShouldBe(OutboxSendStart.Interrupted, "it began and never heard back: it may have gone");
    }

    [Fact]
    public async Task A_stop_confirmation_delivered_again_is_not_sent_twice()
    {
        var whatsApp = new FakeWhatsApp();
        var message = Confirmation();

        await HandleAsync(whatsApp, message);
        await HandleAsync(whatsApp, message);

        whatsApp.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_stop_confirmation_whose_earlier_try_stopped_while_sending_is_not_sent_again()
    {
        var message = Confirmation();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<OutboxSendOnce>().BeginAsync(message.Id, Ct)).ShouldBe(OutboxSendStart.Send);
        }

        var whatsApp = new FakeWhatsApp();
        await HandleAsync(whatsApp, message);

        whatsApp.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_stop_confirmation_the_provider_refused_is_sent_on_the_next_try()
    {
        var message = Confirmation();

        await Should.ThrowAsync<InvalidOperationException>(() => HandleAsync(new FakeWhatsApp { Refuse = true }, message));
        var whatsApp = new FakeWhatsApp();
        await HandleAsync(whatsApp, message);

        whatsApp.Sent.ShouldHaveSingleItem();
    }

    private async Task HandleAsync(IWhatsAppSender whatsApp, OutboxMessage message)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var handler = new WhatsAppReplyConfirmationHandler(
            scope.ServiceProvider.GetRequiredService<HospitalDbContext>(), whatsApp, scope.ServiceProvider.GetRequiredService<OutboxSendOnce>());
        await handler.HandleAsync(message, Ct);
    }

    private static OutboxMessage Confirmation() => new()
    {
        Type = WhatsAppReplyConfirmationHandler.MessageType,
        Payload = JsonSerializer.Serialize(new WhatsAppReplyConfirmation(Guid.NewGuid(), "+919800000002", OptedOut: true, null), Json),
    };

    private sealed class FakeWhatsApp : IWhatsAppSender
    {
        public List<WhatsAppTextMessage> Sent { get; } = [];

        public bool Refuse { get; init; }

        public string Provider => "fake";

        public Task<SendResult> SendTemplateAsync(WhatsAppTemplateMessage message, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SendResult> SendDocumentAsync(WhatsAppDocumentMessage message, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SendResult> SendTextAsync(WhatsAppTextMessage message, CancellationToken cancellationToken)
        {
            if (Refuse)
            {
                return Task.FromResult(SendResult.Fail("The number is not on WhatsApp."));
            }

            Sent.Add(message);
            return Task.FromResult(SendResult.Ok("wa-" + Sent.Count));
        }
    }
}
