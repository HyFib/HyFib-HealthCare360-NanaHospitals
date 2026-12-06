using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.DowntimePrint;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A medicine ordered only when required (SOS, PRN) says how soon the next dose may go (MAR-1, review of 2 December 2026).
/// An in-patient prescription of one is not signed without the least time between doses; signed with it, its line on the
/// ward's chart keeps it, and so does a repeat. A ward order of one names it too, and free text that only mentions "PRN" or
/// "SOS" is refused. The ward gives the next dose no sooner, and no more often in 24 hours, than the order says (given now,
/// or charted for later and recorded as given then; two nurses at once are judged one after the other), and the downtime
/// sheet and pack print the limits.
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

        // Paper keeps to the same limits: the ward's downtime sheet and the downtime pack print them.
        var wardId = (await doctor.GetAsync<AdmissionDetail>($"{DischargeStays.Admissions}/{stay.Id}")).WardId.ShouldNotBeNull();
        var sheet = (await nurse.GetAsync<DowntimeWardPack>($"/api/v1/inpatient/downtime-print?wardId={wardId}")).Wards
            .SelectMany(w => w.Patients).Single(p => p.AdmissionId == stay.Id);
        sheet.Medications.Single(m => m.OrderId == order.Id).Limits.ShouldBe("at least 4 hours apart, at most 2 doses in 24 hours");
        var pack = await nurse.PostAsync<DowntimePack>("/api/v1/downtime/pack", new { });
        pack.Sections.Single(s => s.Key == "mar").Tables.SelectMany(t => t.Rows)
            .ShouldContain(r => r[3] == "PRN (as needed; at least 4 hours apart, at most 2 doses in 24 hours)");
    }

    [Fact]
    public async Task Free_text_that_only_mentions_when_required_is_not_an_order_and_a_two_day_interval_is_kept()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");

        // "SOS 6 hourly" or "Q6H PRN" read as neither a schedule nor a medicine given when required: the doctor writes SOS.
        foreach (var frequency in new[] { "SOS 6 hourly", "Q6H PRN", "when required" })
        {
            using var refused = await doctor.SendRawAsync(HttpMethod.Post, Orders(stay.Id), WardOrder(paracetamol, minIntervalHours: null) with { Frequency = frequency });
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, frequency);
            (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("errors").TryGetProperty("frequency", out _).ShouldBeTrue(frequency);
        }

        // Every 48 hours at the least: a dose given 30 hours ago keeps the next away.
        var order = await doctor.PostAsync<MedicationOrderDto>(Orders(stay.Id), WardOrder(paracetamol, minIntervalHours: 48m));
        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true));
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddHours(-30));
        (await RefusalAsync(nurse, Mar(stay.Id), Dose(order.Id, givenNow: true))).ShouldBe(PrnLimits.TooSoonCode);
        (await GivenAsync(order.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_weekly_order_is_not_given_again_the_next_day_but_is_on_its_day_a_week_on()
    {
        // A weekly order has no schedule, so each dose is charted as an extra one; those had no limit, and weekly methotrexate
        // could be charted every day (medication-safety-3, review of 4 December 2026).
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>(Orders(stay.Id), WardOrder(paracetamol, minIntervalHours: null) with { Frequency = "Weekly" });

        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true));
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddDays(-1));
        (await RefusalAsync(nurse, Mar(stay.Id), Dose(order.Id, givenNow: true))).ShouldBe(PrnLimits.LongIntervalCode);
        (await GivenAsync(order.Id)).ShouldBe(1);

        // A weekly dose is due on its day, a week on (SRS revision 2.5): six days on is the day before it.
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddDays(-7));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay.Id), Dose(order.Id, givenNow: true))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task Two_nurses_charting_a_dose_at_the_same_moment_are_judged_one_after_the_other()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var other = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var order = await doctor.PostAsync<MedicationOrderDto>(Orders(stay.Id),
            WardOrder(await DrugAsync(doctor, "Paracetamol", "DRG-PCM500"), minIntervalHours: 6m));

        // Both press "Record as given" at once: one dose is charted, and the other is refused as too soon after it.
        var sent = await Task.WhenAll(
            nurse.SendRawAsync(HttpMethod.Post, Mar(stay.Id), Dose(order.Id, givenNow: true)),
            other.SendRawAsync(HttpMethod.Post, Mar(stay.Id), Dose(order.Id, givenNow: true)));
        try
        {
            sent.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
            sent.Single(r => !r.IsSuccessStatusCode).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        finally
        {
            Array.ForEach(sent, r => r.Dispose());
        }

        (await GivenAsync(order.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_refill_of_a_line_written_before_the_least_time_was_asked_for_says_to_repeat_it()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, Request(patient.Id, stay.Id, paracetamol, minIntervalHours: 6m, refills: 1));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign", Sign(draft))).Prescription;

        // As a line signed before the least time between doses was asked for.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<PrescriptionItem>().SingleAsync(i => i.PrescriptionId == signed.Id, Ct)).MinIntervalHours = null;
            await db.SaveChangesAsync(Ct);
        }

        using var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{signed.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        problem.GetProperty("code").GetString().ShouldBe("prescription.prn_interval_missing");
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("a refill can't be edited");
        (await doctor.GetAsync<PrescriptionDto>($"{Prescriptions}/{signed.Id}")).RefillsRemaining.ShouldBe(1);
    }

    [Fact]
    public async Task The_ward_gets_no_line_given_when_required_only_in_words_by_a_refill_or_a_repeat()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = await DrugAsync(doctor, "Paracetamol", "DRG-PCM500");
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, Request(patient.Id, stay.Id, paracetamol, minIntervalHours: 6m, refills: 1));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign", Sign(draft))).Prescription;

        // As a line signed before such text was refused: "Q6H PRN", which no rule reads, and no limits.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var line = await db.Set<PrescriptionItem>().SingleAsync(i => i.PrescriptionId == signed.Id, Ct);
            (line.Frequency, line.CustomFrequency, line.MinIntervalHours) = (DoseFrequency.Custom, "Q6H PRN", null);
            await db.SaveChangesAsync(Ct);
        }

        // A refill can't be edited, so it says to repeat the prescription; nothing is used up.
        using var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{signed.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        problem.GetProperty("code").GetString().ShouldBe(Prescription.PrnFreeTextCode);
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("a refill can't be edited");
        (await doctor.GetAsync<PrescriptionDto>($"{Prescriptions}/{signed.Id}")).RefillsRemaining.ShouldBe(1);

        // The repeat carries the text to its draft, which is not signed as it stands: the doctor chooses SOS with its limits.
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{signed.Id}/repeat");
        (await RefusalAsync(doctor, $"{Prescriptions}/{repeat.Id}/sign", Sign(repeat))).ShouldBe(Prescription.PrnFreeTextCode);
    }

    // ------------------------------------------------------------------ steps

    private static string Orders(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/medication-orders";

    private static string Mar(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/mar";

    /// <summary>A medicine of the seeded drug master, found as a prescriber finds it: by name.</summary>
    private static async Task<PrescribableDrug> DrugAsync(ApiClient doctor, string name, string code) =>
        (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(name)}")).Single(d => d.Code == code);

    /// <summary>An in-patient prescription on the stay: 1 tablet of the drug when required for fever, for 3 days.</summary>
    private static CreatePrescriptionRequest Request(Guid patientId, Guid stayId, PrescribableDrug drug, decimal? minIntervalHours, int? most = null,
        int refills = 0) =>
        new(patientId, EncounterId: null, VisitId: null, stayId, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: refills,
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

    /// <summary>The dose charted as given at <paramref name="at"/>, as one written up from paper after a downtime would be.</summary>
    private async Task GivenAtAsync(Guid entryId, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var dose = await db.Set<MedicationAdministration>().IgnoreQueryFilters().SingleAsync(d => d.Id == entryId, Ct);
        (dose.ScheduledAt, dose.AdministeredAt) = (at, at);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>How many doses of the order are charted as given.</summary>
    private async Task<int> GivenAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .CountAsync(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Given, Ct);
    }
}
