using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The maximum daily dose of a medicine typed in on the chart with no order adds the same medicine given in the 24 hours before it
/// (SRS revision 2.7). Two typed-in doses that each pass the maximum alone are refused together; a dose given more than 24 hours
/// before, another medicine, and a dose that cannot be read do not count.
/// </summary>
public sealed class TypedDoseDayTests(HospitalServer server)
{
    private const string OrderRequired = "medication.order_required";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Typed_in_doses_that_each_pass_but_together_pass_the_maximum_are_refused_the_second_time()
    {
        var (nurse, patientId, stay) = await TypedInAsync();
        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay), Typed("Tab. Paracetamol 500 mg", "2500 mg", await WitnessAsync(nurse, patientId)));
        first.Status.ShouldBe(MarStatus.Given);

        // Together 5000 mg in the day, above paracetamol's 4000 mg: nobody ordered it, so no reason lets it go.
        var refused = await RefusalAsync(nurse, Mar(stay), Typed("Tab. Paracetamol 500 mg", "2500 mg", await WitnessAsync(nurse, patientId)), data: true);
        refused.Code.ShouldBe(OrderRequired);
        refused.Data.EnumerateArray().ShouldContain(a => a.GetProperty("kind").GetString() == "MaxDose" && a.GetProperty("isBlocking").GetBoolean());
        (await DosesAsync(stay)).ShouldBe(1);

        // More than a day after the first, it no longer counts.
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddHours(-25));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Typed("Tab. Paracetamol 500 mg", "2500 mg", await WitnessAsync(nurse, patientId)))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task A_typed_in_dose_of_another_medicine_does_not_count_and_one_that_cannot_be_read_is_charted_as_not_verified()
    {
        var (nurse, patientId, stay) = await TypedInAsync();
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Typed("Tab. Paracetamol 500 mg", "2500 mg", await WitnessAsync(nurse, patientId)))).Status.ShouldBe(MarStatus.Given);

        // Another medicine adds nothing to paracetamol's day.
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Typed("Tab. Ibuprofen 400 mg", "2000 mg", await WitnessAsync(nurse, patientId)))).Status.ShouldBe(MarStatus.Given);

        // A dose that cannot be read to milligrams is not blocked: it stays "not verified", as before.
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Typed("Tab. Paracetamol 500 mg", "one tablet", await WitnessAsync(nurse, patientId)))).Status.ShouldBe(MarStatus.Given);
        (await DosesAsync(stay)).ShouldBe(3);
    }

    // ------------------------------------------------------------------ steps

    /// <summary>An admitted patient, and the ward's nurse, with a second nurse signed in for the witness of a dose nobody ordered.</summary>
    private async Task<(ApiClient Nurse, Guid PatientId, Guid Stay)> TypedInAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        await server.SignInAsync(Users.SecondNurse);
        return (server.FromOwnAddress(nurse), patient.Id, stay.Id);
    }

    private static string Mar(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/mar";

    /// <summary>A medicine typed in with no order, given now, witnessed.</summary>
    private static AddAdHocDoseRequest Typed(string drug, string dose, Guid witness) =>
        new(null, drug, dose, "Oral", null, true, Reason: "Pain", BatchNumber: null, WitnessConfirmationId: witness, Notes: null);

    /// <summary>The second nurse's confirmation, at the recording nurse's screen.</summary>
    private async Task<Guid> WitnessAsync(ApiClient recording, Guid patientId) =>
        (await recording.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "mar.dose", patientId })).ConfirmationId;

    /// <summary>The code and message of an unprocessable refusal, with the alerts it carries.</summary>
    private static async Task<(string? Code, JsonElement Data)> RefusalAsync(ApiClient api, string path, object body, bool data = false)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        return (problem.GetProperty("code").GetString(), data && problem.TryGetProperty("data", out var alerts) ? alerts.Clone() : default);
    }

    /// <summary>The dose charted as given at <paramref name="at"/>, as one written up from paper after a downtime would be.</summary>
    private async Task GivenAtAsync(Guid entryId, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var dose = await db.Set<MedicationAdministration>().IgnoreQueryFilters().SingleAsync(d => d.Id == entryId, Ct);
        (dose.ScheduledAt, dose.AdministeredAt) = (at, at);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> DosesAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .CountAsync(m => m.AdmissionId == admissionId && m.Status == MarStatus.Given, Ct);
    }
}
