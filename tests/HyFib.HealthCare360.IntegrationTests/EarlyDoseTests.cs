using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A dose of a slot on the medication chart, of any medicine, is charted as given no earlier than the ward's grace period
/// before the slot, nor before its order was written (review medication-safety-6; SRS revision 2.5): earlier is refused
/// (422 <c>mar.too_early</c>, saying when the dose is due and from when it can be charted; before the order, 400 on the time),
/// and the dose stays due. The hospital's setting (<c>inpatient.marGraceMinutes</c>) moves the bound. An extra dose keeps its
/// own path. Paracetamol, which no stewardship covers, charted as given twelve hours before its slot was the defect. Slots are
/// put near now, so none of it depends on the time of day.
/// </summary>
public sealed class EarlyDoseTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dose_is_charted_as_given_from_the_grace_period_before_its_slot_and_refused_before_it()
    {
        var (nurse, _, order) = await OrderAsync();
        var slots = await SlotsAsync(order.Id, DateTimeOffset.UtcNow.AddMinutes(20), DateTimeOffset.UtcNow.AddMinutes(45));

        // Due in 20 minutes, inside the 30 minutes' grace: charted, at the time it is given.
        var given = await nurse.PostAsync<MarEntryDto>(Record(slots[0].Id), Given(slots[0].Version));
        given.Status.ShouldBe(MarStatus.Given);
        given.AdministeredAt!.Value.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));

        // Due in 45 minutes: refused, saying when it is due and from when it can be charted, and it stays due.
        var refused = await RefusalAsync(nurse, Record(slots[1].Id), Given(slots[1].Version));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "mar.too_early"));
        refused.Detail.ShouldContain(
            $"This dose is due at {Local(slots[1].ScheduledAt)}: it can be charted as given from {Local(slots[1].ScheduledAt.AddMinutes(-30))}.");
        (await StatusAsync(slots[1].Id)).ShouldBe(MarStatus.Due);
    }

    [Fact]
    public async Task The_hospitals_grace_period_moves_the_bound()
    {
        var (nurse, _, order) = await OrderAsync();
        var admin = await server.SignInAsync(Users.Admin);

        // An hour and a half, for a ward whose rounds start that much earlier.
        await server.SaveSettingAsync(admin, MarService.GraceSetting, new SaveSettingRequest(JsonValue.Create(90), null, false, null));
        try
        {
            var slots = await SlotsAsync(order.Id, DateTimeOffset.UtcNow.AddMinutes(75), DateTimeOffset.UtcNow.AddMinutes(105));

            (await nurse.PostAsync<MarEntryDto>(Record(slots[0].Id), Given(slots[0].Version))).Status.ShouldBe(MarStatus.Given);
            var refused = await RefusalAsync(nurse, Record(slots[1].Id), Given(slots[1].Version));
            refused.Code.ShouldBe("mar.too_early");
            refused.Detail.ShouldContain($"it can be charted as given from {Local(slots[1].ScheduledAt.AddMinutes(-90))}.");
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(MarService.GraceSetting, null, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_dose_is_not_charted_as_given_before_its_order_was_written()
    {
        var (nurse, _, order) = await OrderAsync();
        var ordered = await OrderedAtAsync(order.Id);
        var slot = (await SlotsAsync(order.Id, ordered.AddMinutes(-5)))[0];

        var refused = await RefusalAsync(nurse, Record(slot.Id), Given(slot.Version, ordered.AddMinutes(-2)));
        refused.Status.ShouldBe(HttpStatusCode.BadRequest);
        refused.Fields.ShouldBe(["administeredAt"]);
        refused.Detail.ShouldBe("The dose cannot be given before it was ordered.");

        (await nurse.PostAsync<MarEntryDto>(Record(slot.Id), Given(slot.Version, ordered))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task An_extra_dose_put_on_the_chart_for_later_is_recorded_as_given_when_the_nurse_gives_it()
    {
        var (nurse, stay, order) = await OrderAsync();
        var extra = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay}/mar", new AddAdHocDoseRequest(
            order.Id, null, "1 tab", "Oral", DateTimeOffset.UtcNow.AddHours(3), GivenNow: false, Reason: "Fever", BatchNumber: null,
            WitnessConfirmationId: null, Notes: null));
        extra.Status.ShouldBe(MarStatus.Due);

        (await nurse.PostAsync<MarEntryDto>(Record(extra.Id), Given(extra.Version))).Status.ShouldBe(MarStatus.Given, "an extra dose keeps its path");
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A patient admitted, and the doctor's ward order of one paracetamol tablet by mouth three times a day: its doses are on the round.</summary>
    private async Task<(ApiClient Nurse, Guid Stay, MedicationOrderDto Order)> OrderAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));
        return (nurse, stay.Id, order);
    }

    /// <summary>The order's first doses on the round, put at <paramref name="times"/>, oldest first: each with its version and time.</summary>
    private async Task<List<(Guid Id, uint Version, DateTimeOffset ScheduledAt)>> SlotsAsync(Guid orderId, params DateTimeOffset[] times)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var doses = await db.Set<MedicationAdministration>().IgnoreQueryFilters()
            .Where(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Due && !d.IsAdHoc)
            .OrderBy(d => d.ScheduledAt)
            .Take(times.Length)
            .ToListAsync(Ct);
        doses.Count.ShouldBe(times.Length, "a TDS order has its first doses charted");
        for (var i = 0; i < times.Length; i++)
        {
            doses[i].ScheduledAt = times[i];
        }

        await db.SaveChangesAsync(Ct);
        var ids = doses.Select(d => d.Id).ToList();
        var saved = await db.Set<MedicationAdministration>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .Select(d => new { d.Id, d.Version, d.ScheduledAt })
            .ToListAsync(Ct);
        return [.. ids.Select(id => saved.Single(d => d.Id == id)).Select(d => (d.Id, d.Version, d.ScheduledAt))];
    }

    private static string Record(Guid entryId) => $"/api/v1/nursing/mar/{entryId}/record";

    private static RecordAdministrationRequest Given(uint version, DateTimeOffset? at = null) => new(MarStatus.Given, at, null, null, null, null, version);

    /// <summary>A time in India as the refusal writes it.</summary>
    private static string Local(DateTimeOffset at) => IndiaClock.ToLocal(at).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The status, code, message and fields the request is refused with.</summary>
    private static async Task<(HttpStatusCode Status, string? Code, string Detail, string[] Fields)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.IsSuccessStatusCode.ShouldBeFalse(text);
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        string[] fields = problem.TryGetProperty("errors", out var errors) ? [.. errors.EnumerateObject().Select(p => p.Name)] : [];
        var code = problem.TryGetProperty("code", out var found) ? found.GetString() : null;
        return (response.StatusCode, code, problem.GetProperty("detail").GetString() ?? "", fields);
    }

    private async Task<MarStatus> StatusAsync(Guid entryId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .Where(d => d.Id == entryId).Select(d => d.Status).SingleAsync(Ct);
    }

    private async Task<DateTimeOffset> OrderedAtAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationOrder>().IgnoreQueryFilters()
            .Where(o => o.Id == orderId).Select(o => o.CreatedAt).SingleAsync(Ct);
    }
}
