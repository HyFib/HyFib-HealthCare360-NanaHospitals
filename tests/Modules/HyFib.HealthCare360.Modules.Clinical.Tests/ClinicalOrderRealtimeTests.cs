using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// How the order lists open in the EMR hear of a department's change to an order line: the push is queued in the
/// department's own unit of work, once per order however many of its lines the save moves, and goes to the facility's
/// screens with the ids they refetch by, on the lane that stays inside the hospital.
/// </summary>
public sealed class ClinicalOrderRealtimeTests
{
    [Fact]
    public void A_save_that_moves_several_lines_of_an_order_queues_one_push_for_it_and_one_for_another_order()
    {
        using var db = ClinicalModelTests.CreateContext();
        var outbox = new Outbox(db, Substitute.For<ICurrentUser>(), TimeProvider.System);
        var order = Order();
        var other = Order();

        // The tests of a report released together are announced one by one in the same save: two lines of the order, then
        // a line of another order.
        ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
        ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
        ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, other);

        var queued = Queued(db);
        queued.Select(m => m.Read<ClinicalOrderChanged>()).ShouldBe(
            [new ClinicalOrderChanged(order.FacilityId, order.Id, order.PatientId), new ClinicalOrderChanged(other.FacilityId, other.Id, other.PatientId)],
            ignoreOrder: true);
        queued.ShouldAllBe(m => m.Type == "clinical.order.changed" && m.FacilityId == m.Read<ClinicalOrderChanged>().FacilityId
                                && m.ExpiresAt == m.CreatedAt + TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void A_push_an_earlier_save_made_does_not_stand_for_the_next_change()
    {
        using var db = ClinicalModelTests.CreateContext();
        var outbox = new Outbox(db, Substitute.For<ICurrentUser>(), TimeProvider.System);
        var order = Order();
        ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);

        // The first save has gone, its push with it; the order changes again in the same piece of work.
        db.ChangeTracker.Entries<OutboxMessage>().ShouldHaveSingleItem().State = EntityState.Unchanged;
        ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);

        Queued(db).ShouldHaveSingleItem().Read<ClinicalOrderChanged>().OrderId.ShouldBe(order.Id);
    }

    [Fact]
    public async Task The_push_tells_the_facilitys_screens_which_order_of_which_patient_changed_on_the_local_lane()
    {
        using var db = ClinicalModelTests.CreateContext();
        var order = Order();
        ClinicalOrderRealtime.ChangedAfterCommit(db, new Outbox(db, Substitute.For<ICurrentUser>(), TimeProvider.System), order);
        var realtime = Substitute.For<IRealtimePublisher>();
        var handler = new ClinicalOrderChangedHandler(realtime);

        await handler.HandleAsync(Queued(db).ShouldHaveSingleItem(), TestContext.Current.CancellationToken);

        // What the staff app's order lists read: the event, on the facility's topic, with the order's and the patient's ids.
        (handler.Type, handler.Lane).ShouldBe(("clinical.order.changed", OutboxLane.Local));
        var sent = realtime.ReceivedCalls().ShouldHaveSingleItem();
        sent.GetMethodInfo().Name.ShouldBe(nameof(IRealtimePublisher.ToFacilityAsync));
        var arguments = sent.GetArguments();
        (arguments[0], arguments[1]).ShouldBe((order.FacilityId, "clinical.order.changed"));
        JsonSerializer.Serialize(arguments[2], JsonSerializerOptions.Web).ShouldBe($$"""{"id":"{{order.Id}}","patientId":"{{order.PatientId}}"}""");
    }

    [Fact]
    public async Task An_order_placed_with_a_booking_is_queued_once_and_tells_the_facilitys_screens_on_the_local_lane()
    {
        using var db = ClinicalModelTests.CreateContext();
        var order = Order();
        ClinicalOrderRealtime.PlacedAfterCommit(new Outbox(db, Substitute.For<ICurrentUser>(), TimeProvider.System), order);

        // Queued in the booking's unit of work, for ten minutes, with the ids the screens refetch by.
        var queued = Queued(db).ShouldHaveSingleItem();
        (queued.Type, queued.FacilityId, queued.ExpiresAt).ShouldBe(("clinical.order.placed", order.FacilityId, queued.CreatedAt + TimeSpan.FromMinutes(10)));
        queued.Read<ClinicalOrderPlaced>().ShouldBe(new ClinicalOrderPlaced(order.FacilityId, order.Id, order.PatientId));

        var realtime = Substitute.For<IRealtimePublisher>();
        var handler = new ClinicalOrderPlacedHandler(realtime);
        await handler.HandleAsync(queued, TestContext.Current.CancellationToken);

        // What the staff app's order lists read, as the order endpoints send it: the event, on the facility's topic, with the
        // order's and the patient's ids.
        (handler.Type, handler.Lane).ShouldBe(("clinical.order.placed", OutboxLane.Local));
        var sent = realtime.ReceivedCalls().ShouldHaveSingleItem();
        sent.GetMethodInfo().Name.ShouldBe(nameof(IRealtimePublisher.ToFacilityAsync));
        var arguments = sent.GetArguments();
        (arguments[0], arguments[1]).ShouldBe((order.FacilityId, "clinical.order.placed"));
        JsonSerializer.Serialize(arguments[2], JsonSerializerOptions.Web).ShouldBe($$"""{"id":"{{order.Id}}","patientId":"{{order.PatientId}}"}""");
    }

    private static ClinicalOrder Order() => new()
    {
        FacilityId = Guid.CreateVersion7(),
        OrderNumber = "NHOR260000001",
        PatientId = Guid.CreateVersion7(),
    };

    /// <summary>The pushes the unit of work would save.</summary>
    private static List<OutboxMessage> Queued(HospitalDbContext db) =>
        [.. db.ChangeTracker.Entries<OutboxMessage>().Where(m => m.State == EntityState.Added).Select(m => m.Entity)];
}
