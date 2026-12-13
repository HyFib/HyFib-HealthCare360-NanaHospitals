using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The operation theatre charges its own tariff with each operation: its time, the surgeon's and the anaesthetist's fees,
/// implants and consumables. Completing an operation charges its procedure as well, so over the real API the OT desk can
/// neither book one of them as an operation's procedure nor change an operation's procedure to one, naming the service and
/// why, while an operation from the catalogue is booked and planned as before.
/// </summary>
public sealed class OtTariffProcedureTests(HospitalServer server)
{
    private const string Refusal =
        "Surgeon fee is not an operation: the operation theatre charges it with each operation, for the surgeon who operates.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_ot_desk_neither_books_nor_plans_the_theatres_fee_as_an_operation()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var surgeonId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        var surgeonFee = await ServiceAsync(doctor, OtServiceCodes.SurgeonFee);
        var hernia = await ServiceAsync(doctor, "PROC-HERNIA");

        // A hernia repair from the catalogue is booked into a slot and the patient received in pre-op.
        var c = await new TheatreCases(server).InPreOpAsync(Laterality.Left, hernia.Name, procedureServiceItemId: hernia.Id);

        // Another operation for the patient, booked with the surgeon's fee as its procedure: refused.
        var booked = await ProblemAsync(doctor, HttpMethod.Post, TheatreCases.Bookings, new CreateSurgeryBookingRequest(
            PatientId: c.PatientId, AdmissionId: null, VisitId: c.VisitId, ProcedureServiceItemId: surgeonFee.Id, ProcedureCode: null,
            ProcedureName: surgeonFee.Name, Laterality: Laterality.NotApplicable, Diagnosis: "For the theatre's checks", SurgeonId: surgeonId,
            AssistantIds: null, AnaesthetistId: null, AnaesthesiaType: AnaesthesiaType.Local, Priority: SurgeryPriority.Elective,
            PreferredDate: null, TheatreId: null, ScheduledStart: null, ScheduledEnd: null, Notes: null));
        booked.GetProperty("errors").GetProperty("procedureServiceItemId")[0].GetString().ShouldBe(Refusal);

        // The hernia repair's procedure changed to the fee: refused, and the plan stays as it was.
        var plan = TheatreCases.Plan(await doctor.GetAsync<SurgeryDetail>(c.Path));
        var planned = await ProblemAsync(doctor, HttpMethod.Put, c.Path,
            plan with { ProcedureServiceItemId = surgeonFee.Id, ProcedureCode = null, ProcedureName = surgeonFee.Name });
        planned.GetProperty("errors").GetProperty("procedureServiceItemId")[0].GetString().ShouldBe(Refusal);
        (await doctor.GetAsync<SurgeryDetail>(c.Path)).ProcedureServiceItemId.ShouldBe(hernia.Id);

        // Its plan saved again with the operation itself is taken as before.
        await doctor.PutAsync(c.Path, plan);
        (await doctor.GetAsync<SurgeryDetail>(c.Path)).ProcedureServiceItemId.ShouldBe(hernia.Id);
    }

    /// <summary>The service <paramref name="code"/> as the masters list it.</summary>
    private static async Task<ServiceItemDto> ServiceAsync(ApiClient api, string code) =>
        (await api.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code);

    /// <summary>The answer is 400: its problem.</summary>
    private static async Task<JsonElement> ProblemAsync(ApiClient api, HttpMethod method, string path, object body)
    {
        using var response = await api.SendRawAsync(method, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }
}
