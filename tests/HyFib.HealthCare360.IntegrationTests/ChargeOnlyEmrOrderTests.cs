using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The operation theatre charges its time, the surgeon's and the anaesthetist's fees, implants and consumables with each
/// operation, and the blood bank a cross-match for each unit it cross-matches. Over the real API the EMR neither offers nor
/// takes an order for any of them, naming the service and why, while the operations and the blood a doctor orders stay
/// offered. One that reaches the departments all the same books no operation and asks the blood bank for no blood.
/// </summary>
public sealed class ChargeOnlyEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";

    /// <summary>What the theatre and the blood bank charge by themselves, each with the EMR's refusal of an order for it.</summary>
    private static readonly Dictionary<string, string> Refusals = new()
    {
        [OtServiceCodes.MajorTheatreHour] = "OT charges — major theatre (per hour) cannot be ordered from the EMR: "
                                            + "the operation theatre charges its time with each operation, from the time the patient spends in theatre.",
        [OtServiceCodes.MinorTheatreHour] = "OT charges — minor theatre (per hour) cannot be ordered from the EMR: "
                                            + "the operation theatre charges its time with each operation, from the time the patient spends in theatre.",
        [OtServiceCodes.SurgeonFee] = "Surgeon fee cannot be ordered from the EMR: the operation theatre charges it with each operation, for the surgeon who operates.",
        [OtServiceCodes.AnaesthetistFee] = "Anaesthetist fee cannot be ordered from the EMR: "
                                           + "the operation theatre charges it with each operation, for the anaesthetist who gives the anaesthesia.",
        // Seeded as consumables, which the EMR does not order anyway: the refusal still says why.
        [OtServiceCodes.Implant] = "Implant (at invoice price) cannot be ordered from the EMR: "
                                   + "the operation theatre charges each implant it records on an operation, at its invoice price.",
        [OtServiceCodes.Consumable] = "OT consumables (at actuals) cannot be ordered from the EMR: "
                                      + "the operation theatre charges the consumables it records on an operation, at their cost.",
        [BloodBankServiceCodes.CrossMatch] = "Blood grouping and cross-match (per unit) cannot be ordered from the EMR: "
                                             + "the blood bank charges it for each unit it cross-matches for a blood order; order the blood component instead.",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_theatres_tariff_and_the_cross_match_are_neither_offered_nor_ordered_in_the_emr()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The EMR's search offers the operation and the blood a doctor orders...
        (await ServiceAsync(doctor, "PROC-HERNIA", orderable: true)).ShouldNotBeNull();
        (await ServiceAsync(doctor, "BB-PRBC", orderable: true)).ShouldNotBeNull();

        foreach (var (code, refusal) in Refusals)
        {
            // ...and not what the theatre and the blood bank charge by themselves, which the masters still list; an order for one is refused.
            (await ServiceAsync(doctor, code, orderable: true)).ShouldBeNull($"{code} is not offered in the EMR");
            var service = (await ServiceAsync(doctor, code, orderable: false)).ShouldNotBeNull($"the masters list {code}");
            var refused = await ProblemAsync(doctor, Orders, OrderOf(patient.Id, service.Id), HttpStatusCode.BadRequest);
            refused.GetProperty("errors").GetProperty("items")[0].GetString().ShouldBe(refusal);
        }
    }

    [Fact]
    public async Task One_that_reaches_the_departments_all_the_same_books_no_operation_and_asks_for_no_blood()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var me = await doctor.GetAsync<JsonElement>("/api/v1/auth/me");
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // As an order for them placed before the EMR refused them: the theatre books no operation named after its fee, and the
        // blood bank is asked for no blood on a cross-match.
        var feeLine = await PlacedAsync(me, patient.Id, (await ServiceAsync(doctor, OtServiceCodes.SurgeonFee, orderable: false))!);
        var crossMatchLine = await PlacedAsync(me, patient.Id, (await ServiceAsync(doctor, BloodBankServiceCodes.CrossMatch, orderable: false))!);

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<SurgeryBooking>().IgnoreQueryFilters().AnyAsync(b => b.OrderItemId == feeLine, Ct)).ShouldBeFalse();
        (await db.Set<BloodRequest>().IgnoreQueryFilters().AnyAsync(r => r.OrderItemId == crossMatchLine, Ct)).ShouldBeFalse();
    }

    private static PlaceOrderRequest OrderOf(Guid patientId, Guid serviceItemId) => new(
        patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, ClinicalNotes: null,
        [new OrderLineRequest(serviceItemId, Notes: null, Quantity: 1)], OrderSetId: null, ConfirmDuplicates: false);

    /// <summary>The service <paramref name="code"/> as the EMR's search (orderable) or the masters' finds it, if it does.</summary>
    private static async Task<ServiceItemDto?> ServiceAsync(ApiClient api, string code, bool orderable) =>
        (await api.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}" + (orderable ? "&orderable=true" : string.Empty)))
        .FirstOrDefault(s => s.Code == code);

    /// <summary>The departments told that <paramref name="service"/> was ordered for the patient, as the EMR tells them; its line's id.</summary>
    private async Task<Guid> PlacedAsync(JsonElement me, Guid patientId, ServiceItemDto service)
    {
        var line = Guid.CreateVersion7();
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DomainEventDispatcher>().DispatchAsync(new ServiceOrderPlaced(
            line, Guid.CreateVersion7(), "NHOR-BEFORE", patientId, VisitId: null, AdmissionId: null, me.GetProperty("facilityId").GetGuid(),
            service.Id, service.Code, service.Name, service.Category, OrderPriority.Routine, me.GetProperty("practitionerId").GetGuid(),
            ClinicalNotes: null, scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow()), Ct);
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        return line;
    }

    /// <summary>The answer has <paramref name="status"/>: its problem.</summary>
    private static async Task<JsonElement> ProblemAsync(ApiClient api, string path, object body, HttpStatusCode status)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }
}
