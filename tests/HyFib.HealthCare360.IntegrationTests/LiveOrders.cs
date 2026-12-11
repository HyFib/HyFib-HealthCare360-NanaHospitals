using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR with a patient's orders open, as the staff app keeps it live: connected to the events hub, which puts every
/// staff connection on its facility's topic, it refetches the orders when told <c>clinical.order.changed</c> for them. What
/// it was told is read once everything queued until then has been sent (<see cref="AllHeardAsync"/>), so a push that never
/// comes fails the test within seconds, not after the hub's polls have timed out.
/// </summary>
internal sealed class LiveOrders(HospitalServer server, LongPollingHub hub, Guid facilityId) : IAsyncDisposable
{
    /// <summary>
    /// Plenty for the test's own push on the facility's topic, which other screens' events share. A poll comes back with the
    /// next messages, or empty after the server's long-polling timeout (90 seconds: the hub sends no pings over long polling),
    /// so only an outbox that sends nothing at all waits these out.
    /// </summary>
    private const int Polls = 8;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The topic the EMR is told on: its facility's.</summary>
    public string Topic => Topics.Facility(facilityId);

    public static async Task<LiveOrders> OpenAsync(HospitalServer server, ApiClient doctor)
    {
        var facilityId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        return new LiveOrders(server, await LongPollingHub.ConnectAsync(doctor, "/hubs/events"), facilityId);
    }

    /// <summary>What the EMR has been told of the order so far, in order.</summary>
    public IReadOnlyList<Change> Heard(Guid orderId) => [.. hub.Received.Select(Change.Of).OfType<Change>().Where(c => c.OrderId == orderId)];

    /// <summary>
    /// The <paramref name="nth"/> time (from 1) the EMR is told of the order, of everything queued for it so far
    /// (<see cref="AllHeardAsync"/>); the test fails if it was told fewer times.
    /// </summary>
    public async Task<Change> HearAsync(Guid orderId, int nth = 1)
    {
        var heard = await AllHeardAsync(orderId);
        heard.Count.ShouldBeGreaterThanOrEqualTo(nth, "everything queued until now has been sent, so a push not heard yet will not come");
        return heard[nth - 1];
    }

    /// <summary>
    /// Everything the EMR is told of the order, once nothing queued for it can still come: a push of the test's own for
    /// another order, queued now, is sent after every push queued before it (the outbox sends a type's messages one at a
    /// time, in the order they fell due), so once the EMR has heard it, it has heard all of them.
    /// </summary>
    public async Task<IReadOnlyList<Change>> AllHeardAsync(Guid orderId)
    {
        var last = Guid.CreateVersion7();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IOutbox>().Enqueue(ClinicalOrderRealtime.ChangedOutboxType,
                new ClinicalOrderChanged(facilityId, last, Guid.CreateVersion7()), facilityId);
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        }

        while (Heard(last).Count == 0)
        {
            await hub.ReceiveAsync(message => Change.Of(message)?.OrderId == last, Polls);
        }

        return Heard(orderId);
    }

    public ValueTask DisposeAsync() => hub.DisposeAsync();

    /// <summary>A <c>clinical.order.changed</c> the EMR was told: the order and its patient, on which topic, sent when.</summary>
    internal sealed record Change(string Topic, Guid OrderId, Guid PatientId, DateTimeOffset At)
    {
        public static Change? Of(JsonElement message)
        {
            if (!message.TryGetProperty("type", out var type) || type.GetInt32() != 1 || message.GetProperty("target").GetString() != "event")
            {
                return null;
            }

            var envelope = message.GetProperty("arguments")[0];
            if (envelope.GetProperty("name").GetString() != ClinicalOrderRealtime.ChangedEvent)
            {
                return null;
            }

            var payload = envelope.GetProperty("payload");
            return new Change(envelope.GetProperty("topic").GetString()!, payload.GetProperty("id").GetGuid(),
                payload.GetProperty("patientId").GetGuid(), envelope.GetProperty("at").GetDateTimeOffset());
        }
    }
}
