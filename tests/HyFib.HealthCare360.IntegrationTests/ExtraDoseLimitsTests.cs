using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The ward round's extra doses, as decided on 9 December 2026 (SRS revision 2.7). An extra dose of an order the round
/// schedules keeps to the order's doses a day and to the shortest gap between its round times (less the ward's grace
/// period), the round's own doses and extra ones counted together; the round's own dose is not judged here. A new order "as
/// directed" names its least time between doses or its most doses in 24 hours, and the chart keeps to them.
/// </summary>
public sealed class ExtraDoseLimitsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_extra_dose_of_a_twice_a_day_order_is_kept_off_the_dose_before_it_and_the_rounds_own_dose_is_not_judged()
    {
        var (nurse, stay, order) = await OrderAsync("Twice a day");
        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id));
        first.Status.ShouldBe(MarStatus.Given);

        var refused = await RefusalAsync(nurse, Mar(stay), Extra(order.Id));
        refused.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        refused.Detail.ShouldContain("ordered Twice a day");
        refused.Detail.ShouldContain("an extra dose may be given from");
        refused.Detail.ShouldContain("ask the doctor to change it");
        (await GivenAsync(order.Id)).ShouldBe(1);

        // The round's own dose goes on, with the extra dose a minute old: its grace path, not this rule.
        var slot = await FirstDueAsync(order.Id);
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{slot.Id}/record", new RecordAdministrationRequest(MarStatus.Given, null, null, null, null, null, slot.Version)))
            .Status.ShouldBe(MarStatus.Given);
        (await GivenAsync(order.Id)).ShouldBe(2);

        // Twelve hours later, as one written up from paper after a downtime would be, the extra dose is judged at the time given.
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddHours(-30));
        await GivenAtAsync(slot.Id, DateTimeOffset.UtcNow.AddHours(-12));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task Extra_doses_of_a_three_times_a_day_order_stop_at_three_in_any_24_hours_and_the_oldest_stops_counting_after_a_day()
    {
        var (nurse, stay, order) = await OrderAsync("TDS");
        var charted = new List<Guid>();
        foreach (var hoursAgo in new[] { 23, 17, 11 })
        {
            var entry = await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id));
            await GivenAtAsync(entry.Id, DateTimeOffset.UtcNow.AddHours(-hoursAgo));
            charted.Add(entry.Id);
        }

        var refused = await RefusalAsync(nurse, Mar(stay), Extra(order.Id));
        refused.Code.ShouldBe(PrnLimits.ExtraDailyMaximumCode);
        refused.Detail.ShouldContain("at most 3 doses in 24 hours");
        refused.Detail.ShouldContain("the next may be given from");
        (await GivenAsync(order.Id)).ShouldBe(3);

        // The first dose, a day and an hour ago, no longer counts.
        await GivenAtAsync(charted[0], DateTimeOffset.UtcNow.AddHours(-25));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id))).Status.ShouldBe(MarStatus.Given);
        (await GivenAsync(order.Id)).ShouldBe(4);
    }

    [Fact]
    public async Task A_stat_order_is_not_kept_to_the_round_rule()
    {
        var (nurse, stay, order) = await OrderAsync("STAT");
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id))).Status.ShouldBe(MarStatus.Given);
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(order.Id))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task A_new_order_as_directed_must_name_its_limits_and_the_chart_keeps_to_them()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var (nurse, stay, _) = await OrderAsync("OD");
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");

        // With no limit, the order is not taken.
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/admissions/{stay}/medication-orders", Order(paracetamol, "As directed", null, null)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync(Ct));
        }

        // With a least time between doses, it is, and the chart keeps to it as it does an order given when required.
        var directed = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay}/medication-orders", Order(paracetamol, "As directed", 6m, null));
        (directed.MinIntervalHours, directed.MaxDosesPer24Hours).ShouldBe((6m, null));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Extra(directed.Id))).Status.ShouldBe(MarStatus.Given);
        (await RefusalAsync(nurse, Mar(stay), Extra(directed.Id))).Code.ShouldBe(PrnLimits.TooSoonCode);
        (await GivenAsync(directed.Id)).ShouldBe(1);
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A patient admitted, and the doctor's ward order of one paracetamol tablet by mouth at <paramref name="frequency"/>.</summary>
    private async Task<(ApiClient Nurse, Guid Stay, MedicationOrderDto Order)> OrderAsync(string frequency)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", Order(paracetamol, frequency, null, null));
        order.Frequency.ShouldBe(frequency);
        return (nurse, stay.Id, order);
    }

    private static AddMedicationOrderRequest Order(PrescribableDrug drug, string frequency, decimal? hours, int? most) =>
        new(DrugItemId: drug.Id, DrugName: drug.Name, GenericName: drug.GenericName, Strength: drug.Strength, Dose: "1 tab", Route: "Oral", Frequency: frequency,
            DurationDays: 28, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null, MinIntervalHours: hours, MaxDosesPer24Hours: most);

    private static string Mar(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/mar";

    /// <summary>An extra dose of the order, given now.</summary>
    private static AddAdHocDoseRequest Extra(Guid orderId) =>
        new(orderId, null, "1 tab", "Oral", null, true, Reason: "Pain", BatchNumber: null, WitnessConfirmationId: null, Notes: null);

    /// <summary>The code and message of an unprocessable refusal, with the alerts it carries when asked for.</summary>
    private static async Task<(string? Code, string Detail, JsonElement Data)> RefusalAsync(ApiClient api, string path, object body, bool data = false)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        return (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString() ?? "",
            data && problem.TryGetProperty("data", out var alerts) ? alerts.Clone() : default);
    }

    /// <summary>The order's first dose on the round, still due, brought to its round now, with its version.</summary>
    private async Task<(Guid Id, uint Version)> FirstDueAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Due && !d.IsAdHoc)
            .OrderBy(d => d.ScheduledAt)
            .Select(d => d.Id)
            .FirstAsync(Ct);
        return (id, await MarDoses.DueNowAsync(server, id));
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
