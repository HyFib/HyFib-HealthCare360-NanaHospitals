using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR order for dialysis over the real API. The order waits on the dialysis board until the unit books its
/// sessions for it; its line in the EMR goes In progress at the first session and is completed once the sessions ordered are
/// given, each charged as before; cancelling the line closes the order and cancels the sessions still booked. A new
/// dialyzer is charged by the unit at its first use, so the EMR neither offers nor takes an order for one. A doctor with the
/// patient's orders open in the EMR is told of each step the line takes, once the unit's save of it has committed.
/// </summary>
public sealed class DialysisEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Sessions = "/api/v1/dialysis/sessions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sessions_booked_for_an_emr_order_complete_its_line_and_a_new_dialyzer_is_not_ordered()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var patientId = await EnrolledPatientAsync(doctor);

        // The EMR's search offers a dialysis session but not a new dialyzer, which the masters still list; an order for one is refused.
        var offered = await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?category=Dialysis&orderable=true");
        offered.Select(s => s.Code).ShouldContain(DialysisServiceCodes.Session);
        offered.Select(s => s.Code).ShouldNotContain(DialysisServiceCodes.Dialyzer);
        var dialyzer = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?category=Dialysis"))
            .Single(s => s.Code == DialysisServiceCodes.Dialyzer);
        var refused = await ProblemAsync(doctor, Orders, OrderOf(patientId, dialyzer.Id, 1, notes: null), HttpStatusCode.BadRequest);
        refused.GetProperty("errors").GetProperty("items")[0].GetString().ShouldBe(
            "Dialyzer (new) cannot be ordered from the EMR: the dialysis unit charges a new dialyzer at its first use.");

        // The doctor orders two sessions: the order waits on the dialysis board, nothing booked yet.
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patientId, offered.Single(s => s.Code == DialysisServiceCodes.Session).Id, 2, "K+ 6.1, breathless"));
        var line = order.Items.ShouldHaveSingleItem();
        (line.Status, line.Quantity).ShouldBe((OrderItemStatus.Ordered, 2));
        var waiting = (await OpenOrdersAsync(nurse, patientId)).ShouldHaveSingleItem();
        (waiting.OrderNumber, waiting.SessionsOrdered, waiting.SessionsBooked, waiting.SessionsDone, waiting.SessionsToBook, waiting.Enrolled)
            .ShouldBe((order.OrderNumber, 2, 0, 0, 2, true));
        waiting.Notes.ShouldBe("K+ 6.1, breathless");

        // The unit books both sessions for it: the order leaves the list once every session is booked, and a third is refused.
        var first = await BookAsync(nurse, patientId, today, DialysisShift.Evening, waiting.Id);
        (await OpenOrdersAsync(nurse, patientId)).ShouldHaveSingleItem().SessionsBooked.ShouldBe(1);
        var second = await BookAsync(nurse, patientId, today, DialysisShift.Night, waiting.Id);
        (await OpenOrdersAsync(nurse, patientId)).ShouldBeEmpty();
        (await ProblemAsync(nurse, Sessions, Booking(patientId, today.AddDays(1), waiting.Id), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().ShouldBe("dialysis.order_fully_booked");
        (await nurse.GetAsync<DialysisSessionDetail>($"{Sessions}/{first.Id}")).OrderNumber.ShouldBe(order.OrderNumber);

        // The first session started puts the line in progress; it stays so until the last session ordered is given.
        await StartAsync(nurse, first);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress);
        await CompleteAsync(nurse, first);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress, "one of the two sessions ordered is given");
        await StartAsync(nurse, second);
        var last = await CompleteAsync(nurse, second);
        var completed = await LineAsync(doctor, order.Id);
        (completed.Status, completed.ResultReference, completed.CompletedAt).ShouldBe((OrderItemStatus.Completed, last.SessionNumber, last.EndedAt));

        // Billing is as before: each session given is charged, with its new dialyzer, and the order itself charged nothing.
        var charges = (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?patientId={patientId}&pageSize=200")).Items
            .Where(c => c.ServiceCode.StartsWith("DIA-", StringComparison.Ordinal))
            .ToList();
        charges.ShouldAllBe(c => c.SourceModule == ChargeSources.Dialysis);
        charges.Select(c => c.ServiceCode).ShouldBe(
            [DialysisServiceCodes.Session, DialysisServiceCodes.Session, DialysisServiceCodes.Dialyzer, DialysisServiceCodes.Dialyzer], ignoreOrder: true);
    }

    [Fact]
    public async Task Cancelling_the_line_in_the_emr_closes_the_order_and_cancels_the_sessions_still_booked()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var patientId = await EnrolledPatientAsync(doctor);
        var session = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?category=Dialysis&orderable=true&search={DialysisServiceCodes.Session}"))
            .Single(s => s.Code == DialysisServiceCodes.Session);

        // Three sessions ordered: one given, one booked for later in the week.
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patientId, session.Id, 3, notes: null));
        var dialysisOrder = (await OpenOrdersAsync(nurse, patientId)).ShouldHaveSingleItem();
        var given = await BookAsync(nurse, patientId, today, DialysisShift.Evening, dialysisOrder.Id);
        await StartAsync(nurse, given);
        await CompleteAsync(nurse, given);
        var booked = (await nurse.PostAsync<JsonElement>(Sessions, Booking(patientId, today.AddDays(2), dialysisOrder.Id))).GetProperty("id").GetGuid();
        var line = await LineAsync(doctor, order.Id);
        line.Status.ShouldBe(OrderItemStatus.InProgress);

        // The doctor stops the dialysis in the EMR: the line in progress is cancelled, and with it the session still booked.
        await doctor.PostAsync<OrderDto>($"{Orders}/items/{line.Id}/cancel", new CancelOrderRequest("Shifted to CAPD"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
        var cancelled = await nurse.GetAsync<DialysisSessionDetail>($"{Sessions}/{booked}");
        (cancelled.Status, cancelled.CancelReason).ShouldBe((DialysisSessionStatus.Cancelled, "Order cancelled: Shifted to CAPD"));

        // The session given stands, charged; the order takes no further booking and is off the board's list.
        var done = await nurse.GetAsync<DialysisSessionDetail>($"{Sessions}/{given.Id}");
        (done.Status, done.ChargeStatus).ShouldBe((DialysisSessionStatus.Completed, ChargeStatus.Posted));
        (await OpenOrdersAsync(nurse, patientId)).ShouldBeEmpty();
        (await ProblemAsync(nurse, Sessions, Booking(patientId, today.AddDays(3), dialysisOrder.Id), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().ShouldBe("dialysis.order_closed");
    }

    [Fact]
    public async Task The_doctors_emr_is_told_of_the_session_started_and_given_once_the_units_save_of_each_has_committed()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var time = server.Services.GetRequiredService<TimeProvider>();
        var patientId = await EnrolledPatientAsync(doctor);
        var sessionService = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?category=Dialysis&orderable=true"))
            .Single(s => s.Code == DialysisServiceCodes.Session);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patientId, sessionService.Id, 1, notes: null));
        var line = order.Items.ShouldHaveSingleItem();
        var session = await BookAsync(nurse, patientId, time.Today(), DialysisShift.Evening, (await OpenOrdersAsync(nurse, patientId)).ShouldHaveSingleItem().Id);

        // The doctor has the patient's orders open in the EMR.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);

        // The unit's save of the session started is held at the order's line, which it has moved already, until the test
        // lets it go: the EMR is told only after that, once the save has committed.
        DateTimeOffset letGo;
        await using (var hold = await HeldTransaction.HoldAsync(server, $"SELECT 1 FROM clinical.clinical_order_items WHERE id = {line.Id} FOR UPDATE"))
        {
            var starting = StartAsync(nurse, session);
            await HeldTransaction.WaitUntilWaitedOnAsync(server);
            letGo = time.GetUtcNow();
            await hold.ReleaseAsync();
            await starting;
        }

        var started = await emr.HearAsync(order.Id);
        started.At.ShouldBeGreaterThanOrEqualTo(letGo, "the EMR was told of the line while the unit's save of it was still open");
        (started.Topic, started.PatientId).ShouldBe((emr.Topic, patientId));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress, "the EMR refetches when told, and finds the change");

        // The session given completes the line: the EMR is told again, and finds the line completed.
        await CompleteAsync(nurse, session);
        (await emr.HearAsync(order.Id, 2)).PatientId.ShouldBe(patientId);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Completed);

        // Once for each step, and no more.
        (await emr.AllHeardAsync(order.Id)).Count.ShouldBe(2);
    }

    /// <summary>A session booked for an order, on a machine for sero-negative patients that is free in its shift.</summary>
    private sealed record Booked(Guid Id, Guid MachineId);

    private static PlaceOrderRequest OrderOf(Guid patientId, Guid serviceItemId, int quantity, string? notes) => new(
        patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, notes,
        [new OrderLineRequest(serviceItemId, Notes: null, quantity)], OrderSetId: null, ConfirmDuplicates: false);

    /// <summary>A booking for the order on <paramref name="date"/>'s morning, with the machine chosen later.</summary>
    private static ScheduleDialysisRequest Booking(Guid patientId, DateOnly date, Guid orderId) =>
        new(patientId, date, DialysisShift.Morning, MachineId: null, VisitId: null, AdmissionId: null, OrderId: orderId);

    /// <summary>A new patient the nephrologist enrols, on verified, non-reactive screens (sero-negative).</summary>
    private async Task<Guid> EnrolledPatientAsync(ApiClient doctor)
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        await DialysisInfectionStatusTests.PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.Negative);
        return patient.Id;
    }

    private static async Task<List<DialysisOrderListItem>> OpenOrdersAsync(ApiClient nurse, Guid patientId) =>
        await nurse.GetAsync<List<DialysisOrderListItem>>($"/api/v1/dialysis/orders?patientId={patientId}");

    private static async Task<OrderItemDto> LineAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();

    /// <summary>
    /// The session booked for the order on the first sero-negative machine with nothing booked in the shift: the tests share
    /// one server, so another journey's session may hold a machine on the same day.
    /// </summary>
    private static async Task<Booked> BookAsync(ApiClient nurse, Guid patientId, DateOnly date, DialysisShift shift, Guid orderId)
    {
        var board = await nurse.GetAsync<DialysisBoard>($"/api/v1/dialysis/board?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&shift={shift}");
        var machine = board.Machines.First(m => m.SeroDedication == SeroStatus.Negative && m.Status == DialysisMachineStatus.Available
                                                && !m.Sessions.Any(s => s.Shift == shift && s.Status != DialysisSessionStatus.Missed));
        var id = (await nurse.PostAsync<JsonElement>(Sessions, new ScheduleDialysisRequest(patientId, date, shift, machine.Id, null, null, OrderId: orderId)))
            .GetProperty("id").GetGuid();
        return new Booked(id, machine.Id);
    }

    /// <summary>Nurse: disinfects the machine, records the pre-dialysis assessment and connects the patient on a new dialyzer.</summary>
    private static async Task StartAsync(ApiClient nurse, Booked session)
    {
        await nurse.PostAsync($"/api/v1/dialysis/machines/{session.MachineId}/disinfection", new RecordDisinfectionRequest("Heat disinfection with citric acid"));
        await nurse.PostAsync($"{Sessions}/{session.Id}/pre-assessment", new PreDialysisRequest(60.5m, 150, 90, 82, 36.8m, 2000));
        await nurse.PostAsync($"{Sessions}/{session.Id}/start", new StartDialysisRequest(session.MachineId, null,
            new RegisterDialyzerRequest("FX80-" + Letters(8).ToUpperInvariant(), "Fresenius", "FX80", 1.8m), 2000, 500));
    }

    private static async Task<DialysisSessionDetail> CompleteAsync(ApiClient nurse, Booked session)
    {
        await nurse.PostAsync($"{Sessions}/{session.Id}/complete", new CompleteDialysisRequest(58.4m, 130, 80, 78, null, [], null));
        var done = await nurse.GetAsync<DialysisSessionDetail>($"{Sessions}/{session.Id}");
        (done.Status, done.ChargeStatus).ShouldBe((DialysisSessionStatus.Completed, ChargeStatus.Posted));
        return done;
    }

    /// <summary>The answer has <paramref name="status"/>: its problem.</summary>
    private static async Task<JsonElement> ProblemAsync(ApiClient api, string path, object body, HttpStatusCode status)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
