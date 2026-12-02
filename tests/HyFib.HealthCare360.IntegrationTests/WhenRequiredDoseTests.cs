using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A medicine ordered only when required (SOS, PRN) says how soon the next dose may go (MAR-1, review of 2 December 2026).
/// An in-patient prescription of one is not signed without the least time between doses; signed with it, its line on the
/// ward's chart keeps it, and so does a repeat. A ward order of one names it too. The ward gives the next dose no sooner,
/// and no more often in 24 hours, than the order says: given now, or charted for later and recorded as given then.
/// </summary>
public sealed class WhenRequiredDoseTests(HospitalServer server)
{
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_inpatient_prescription_says_how_soon_the_next_dose_may_go_and_the_ward_gives_none_sooner()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");

        // Paracetamol when required for fever, with no least time between doses: not signed for the ward.
        var unlimited = await doctor.PostAsync<PrescriptionDto>(Prescriptions, Request(patient.Id, stay.Id, paracetamol, minIntervalHours: null));
        (await RefusalAsync(doctor, $"{Prescriptions}/{unlimited.Id}/sign", Sign(unlimited))).ShouldBe("prescription.prn_interval_missing");

        // Six-hourly at the least and three doses in 24 hours at the most: signed, and charted with both.
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, Request(patient.Id, stay.Id, paracetamol, minIntervalHours: 6m, most: 3));
        (draft.Items[0].MinIntervalHours, draft.Items[0].DosesPerDay).ShouldBe((6m, 3m));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign", Sign(draft))).Prescription;
        var order = (await nurse.GetAsync<List<MedicationOrderDto>>(Orders(stay.Id))).Single(o => o.PrescriptionId == signed.Id);
        (order.MinIntervalHours, order.MaxDosesPer24Hours, order.Limits).ShouldBe((6m, 3, "at least 6 hours apart, at most 3 doses in 24 hours"));

        // A repeat keeps them.
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{signed.Id}/repeat");
        (repeat.Items[0].MinIntervalHours, repeat.Items[0].DosesPerDay).ShouldBe((6m, 3m));

        // A dose an hour ago: another now is refused, given now or charted for later and recorded as given now.
        await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true, at: DateTimeOffset.UtcNow.AddHours(-1)));
        (await RefusalAsync(nurse, Mar(stay.Id), Dose(order.Id, givenNow: true))).ShouldBe(PrnLimits.TooSoonCode);
        var later = await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: false, at: DateTimeOffset.UtcNow.AddMinutes(30)));
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{later.Id}/record",
            new RecordAdministrationRequest(MarStatus.Given, null, null, null, null, null, later.Version))).ShouldBe(PrnLimits.TooSoonCode);

        // Refused by the patient, the dose is recorded: only a dose given is judged.
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{later.Id}/record",
            new RecordAdministrationRequest(MarStatus.Refused, null, "No fever now: the patient declined it", null, null, null, later.Version)))
            .Status.ShouldBe(MarStatus.Refused);
        (await GivenAsync(order.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_ward_order_given_when_required_names_how_soon_and_how_often_and_the_ward_keeps_to_both()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");

        // Without the least time between doses, the doctor's PRN order is not written: the form shows the field to fill.
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, Orders(stay.Id), WardOrder(paracetamol, minIntervalHours: null)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("errors")
                .TryGetProperty("minIntervalHours", out _).ShouldBeTrue();
        }

        (await nurse.GetAsync<List<MedicationOrderDto>>(Orders(stay.Id))).ShouldBeEmpty();

        // Four-hourly at the least, two doses in 24 hours at the most.
        var order = await doctor.PostAsync<MedicationOrderDto>(Orders(stay.Id), WardOrder(paracetamol, minIntervalHours: 4m, most: 2));
        (order.MinIntervalHours, order.MaxDosesPer24Hours).ShouldBe((4m, 2));

        // Doses ten and five hours ago: one now would be the third in 24 hours, though it is five hours after the last.
        await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true, at: DateTimeOffset.UtcNow.AddHours(-10)));
        await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true, at: DateTimeOffset.UtcNow.AddHours(-5)));
        (await RefusalAsync(nurse, Mar(stay.Id), Dose(order.Id, givenNow: true))).ShouldBe(PrnLimits.DailyMaximumCode);

        // A dose recorded late, two hours after the first and three before the second, is too soon after one and before the other.
        (await RefusalAsync(nurse, Mar(stay.Id), Dose(order.Id, givenNow: true, at: DateTimeOffset.UtcNow.AddHours(-8)))).ShouldBe(PrnLimits.TooSoonCode);
        (await GivenAsync(order.Id)).ShouldBe(2);
    }

    // ------------------------------------------------------------------ steps

    private static string Orders(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/medication-orders";

    private static string Mar(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/mar";

    /// <summary>A medicine of the seeded drug master, found as a prescriber finds it: by name.</summary>
    private static async Task<PrescribableDrug> DrugAsync(ApiClient doctor, string name, string code) =>
        (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(name)}")).Single(d => d.Code == code);

    /// <summary>An in-patient prescription on the stay: 1 tablet of the drug when required for fever, for 3 days.</summary>
    private static CreatePrescriptionRequest Request(Guid patientId, Guid stayId, PrescribableDrug drug, decimal? minIntervalHours, int? most = null) =>
        new(patientId, EncounterId: null, VisitId: null, stayId, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
        [
            new PrescriptionItemRequest(drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, "Oral", "1 tab", DoseFrequency.SOS,
                CustomFrequency: null, DosesPerDay: most, DurationDays: 3, Quantity: 9, Instructions: "For fever above 100 F", IsControlledDrug: false,
                ControlledSchedule: null, MinIntervalHours: minIntervalHours),
        ]);

    private static SignPrescriptionRequest Sign(PrescriptionDto rx) =>
        new(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, rx.Version);

    /// <summary>The doctor's own ward order: 1 tablet of the drug by mouth when required (PRN) for fever.</summary>
    private static AddMedicationOrderRequest WardOrder(PrescribableDrug drug, decimal? minIntervalHours, int? most = null) => new(
        DrugItemId: drug.Id, DrugName: drug.Name, GenericName: drug.GenericName, Strength: drug.Strength, Dose: "1 tab", Route: "Oral", Frequency: "PRN",
        DurationDays: 3, StartAt: null, Instructions: "For fever above 100 F", IsControlledDrug: false, OrderedByPractitionerId: null,
        MinIntervalHours: minIntervalHours, MaxDosesPer24Hours: most);

    /// <summary>A dose of the order given now (at <paramref name="at"/> when given), or charted for then.</summary>
    private static AddAdHocDoseRequest Dose(Guid orderId, bool givenNow, DateTimeOffset? at = null) =>
        new(orderId, null, "1 tab", "Oral", at, givenNow, Reason: "Fever 101 F", BatchNumber: null, WitnessConfirmationId: null, Notes: null);

    /// <summary>The code the request is refused with, as unprocessable.</summary>
    private static async Task<string?> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString();
    }

    /// <summary>How many doses of the order are charted as given.</summary>
    private async Task<int> GivenAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .CountAsync(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Given, Ct);
    }
}
