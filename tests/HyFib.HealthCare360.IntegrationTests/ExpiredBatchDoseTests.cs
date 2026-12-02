using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// No dose is charted as given from a batch that had expired by the day it was given (PH-3, MAR half, review of 2 December
/// 2026): neither an extra dose given now nor a dose on the round recorded as given. A dose from an in-date pack of the same
/// medicine is charted as before. The batch is the one the nurse records, or the one the pharmacy issued the dose from.
/// </summary>
public sealed class ExpiredBatchDoseTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dose_from_an_expired_batch_is_not_charted_as_given_and_one_from_an_in_date_batch_is()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");

        // The doctor's own order, paracetamol three times a day: its doses are on the round.
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

        // The ward has two packs: one whose batch expired yesterday, and one in date.
        var expired = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddDays(-1));
        var inDate = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddYears(1));

        // An extra dose given now from the expired pack is refused, saying which batch expired and when.
        var refused = await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, expired));
        refused.Code.ShouldBe("medication.batch_expired");
        refused.Message.ShouldBe(
            $"Batch {expired} of {paracetamol.Name} expired on {server.Today.AddDays(-1).ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture)}. "
            + "Give the dose from an in-date pack and record its batch number.");

        // A dose on the round recorded as given from it is refused too; from the in-date pack it is charted.
        var due = await FirstDueAsync(order.Id);
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given(expired, due.Version))).Code.ShouldBe("medication.batch_expired");
        var given = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{due.Id}/record", Given(inDate, due.Version));
        (given.Status, given.BatchNumber).ShouldBe((MarStatus.Given, inDate));

        // So is an extra dose from the in-date pack, and one with no batch recorded (the patient's own medicine, say).
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, inDate))).Status.ShouldBe(MarStatus.Given);
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, null))).Status.ShouldBe(MarStatus.Given);
    }

    // ------------------------------------------------------------------ steps

    private static AddAdHocDoseRequest Extra(Guid orderId, string? batch) =>
        new(orderId, null, "1 tab", "Oral", null, GivenNow: true, Reason: "Fever 101 F", BatchNumber: batch, WitnessConfirmationId: null, Notes: null);

    private static RecordAdministrationRequest Given(string batch, uint version) => new(MarStatus.Given, null, null, batch, null, null, version);

    /// <summary>A batch of the item in a store of the stay's facility, with the expiry given, under a number of the test's own.</summary>
    private async Task<string> BatchAsync(Guid admissionId, Guid itemId, DateOnly expiry)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<Admission>().IgnoreQueryFilters().Where(a => a.Id == admissionId).Select(a => a.FacilityId).SingleAsync(Ct);
        var storeId = await db.Set<Store>().IgnoreQueryFilters().Where(s => s.FacilityId == facilityId).OrderBy(s => s.Code).Select(s => s.Id).FirstAsync(Ct);
        var number = "T" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        db.Add(new StockBatch
        {
            FacilityId = facilityId,
            StoreId = storeId,
            ItemId = itemId,
            BatchNumber = number,
            ExpiryDate = expiry,
            Mrp = 2m,
            PurchaseRate = 1m,
            GstRate = 12m,
            ReceivedOn = expiry.AddYears(-2),
        });
        await db.SaveChangesAsync(Ct);
        return number;
    }

    /// <summary>The order's first dose on the round, still due, with its version.</summary>
    private async Task<(Guid Id, uint Version)> FirstDueAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var dose = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Due)
            .OrderBy(d => d.ScheduledAt)
            .Select(d => new { d.Id, d.Version })
            .FirstAsync(Ct);
        return (dose.Id, dose.Version);
    }

    /// <summary>The code and message the request is refused with, as unprocessable.</summary>
    private static async Task<(string? Code, string? Message)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString());
    }
}
