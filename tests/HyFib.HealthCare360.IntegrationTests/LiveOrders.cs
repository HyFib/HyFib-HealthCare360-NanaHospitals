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
/// staff connection on its facility's topic, it refetches the orders when told <c>clinical.order.placed</c> or
/// <c>clinical.order.changed</c> for its patient. What it was told is read once everything queued until then has been sent
/// (<see cref="AllHeardAsync"/>), so a push that never comes fails the test within seconds, not after the hub's polls have
/// timed out.
/// </summary>
internal sealed class LiveOrders(HospitalServer server, LongPollingHub hub, Guid facilityId) : IAsyncDisposable
{
    /// <summary>
    /// Plenty for the outbox to send each of the test's own pushes. They go on the facility's topic, behind every push of
    /// their type still queued (by the tests before, too) and among other screens' events, so how many polls they take
    /// depends on how busy the topic is (eight were too few in CI); the time they take does not. A poll comes back with the
    /// next messages, or empty after the server's long-polling timeout (90 seconds: the hub sends no pings over long polling),
    /// so an outbox that sends nothing at all fails the test in this time, not in several of those.
    /// </summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The topic the EMR is told on: its facility's.</summary>
    public string Topic => Topics.Facility(facilityId);

    public static async Task<LiveOrders> OpenAsync(HospitalServer server, ApiClient doctor)
    {
        var facilityId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        return new LiveOrders(server, await LongPollingHub.ConnectAsync(doctor, "/hubs/events"), facilityId);
    }

    /// <summary>What the EMR has been told of the order so far by event <paramref name="name"/>, in order.</summary>
    public IReadOnlyList<Change> Heard(Guid orderId, string name = ClinicalOrderRealtime.ChangedEvent) =>
        [.. hub.Received.Select(Change.Of).OfType<Change>().Where(c => c.OrderId == orderId && c.Name == name)];

    /// <summary>
    /// The <paramref name="nth"/> time (from 1) the EMR is told of the order by event <paramref name="name"/>, of everything
    /// queued for it so far (<see cref="AllHeardAsync"/>); the test fails if it was told fewer times.
    /// </summary>
    public async Task<Change> HearAsync(Guid orderId, int nth = 1, string name = ClinicalOrderRealtime.ChangedEvent)
    {
        var heard = await AllHeardAsync(orderId, name);
        heard.Count.ShouldBeGreaterThanOrEqualTo(nth, "everything queued until now has been sent, so a push not heard yet will not come");
        return heard[nth - 1];
    }

    /// <summary>
    /// Everything the EMR is told of the order by event <paramref name="name"/>, once nothing queued for it can still come: a
    /// push of the test's own for another order, queued now, is sent after every push of its type queued before it (the
    /// outbox sends a type's messages one at a time, in the order they fell due, and the types side by side), so once the
    /// EMR has heard one of each type, it has heard all of them.
    /// </summary>
    public async Task<IReadOnlyList<Change>> AllHeardAsync(Guid orderId, string name = ClinicalOrderRealtime.ChangedEvent)
    {
        var (lastChanged, lastPlaced) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();
            outbox.Enqueue(ClinicalOrderRealtime.ChangedOutboxType, new ClinicalOrderChanged(facilityId, lastChanged, Guid.CreateVersion7()), facilityId);
            outbox.Enqueue(ClinicalOrderRealtime.PlacedOutboxType, new ClinicalOrderPlaced(facilityId, lastPlaced, Guid.CreateVersion7()), facilityId);
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        }

        while (Heard(lastChanged).Count == 0 || Heard(lastPlaced, ClinicalOrderRealtime.PlacedEvent).Count == 0)
        {
            await hub.ReceiveAsync(message => Change.Of(message)?.OrderId is { } id && (id == lastChanged || id == lastPlaced), Wait);
        }

        return Heard(orderId, name);
    }

    public ValueTask DisposeAsync() => hub.DisposeAsync();

    /// <summary>
    /// A <c>clinical.order.placed</c> or <c>clinical.order.changed</c> the EMR was told: which, of the order and its patient,
    /// on which topic, sent when.
    /// </summary>
    internal sealed record Change(string Name, string Topic, Guid OrderId, Guid PatientId, DateTimeOffset At)
    {
        public static Change? Of(JsonElement message)
        {
            if (!message.TryGetProperty("type", out var type) || type.GetInt32() != 1 || message.GetProperty("target").GetString() != "event")
            {
                return null;
            }

            var envelope = message.GetProperty("arguments")[0];
            var name = envelope.GetProperty("name").GetString();
            if (name is not (ClinicalOrderRealtime.PlacedEvent or ClinicalOrderRealtime.ChangedEvent))
            {
                return null;
            }

            var payload = envelope.GetProperty("payload");
            return new Change(name, envelope.GetProperty("topic").GetString()!, payload.GetProperty("id").GetGuid(),
                payload.GetProperty("patientId").GetGuid(), envelope.GetProperty("at").GetDateTimeOffset());
        }
    }
}
